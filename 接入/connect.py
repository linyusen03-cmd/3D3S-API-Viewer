"""以只读方式接入现有的 3D3S Design 2024.3 for AutoCAD 2018 活动图。"""
import argparse
import importlib.util
from collections import Counter
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import time

import psutil
import win32api
import win32com.client
import win32event
import win32process
import winerror

HOME = Path(__file__).resolve().parent
# 模块也会被其他外部脚本从绝对路径导入，不能依赖启动时的当前目录。
_spec = importlib.util.spec_from_file_location("three_ds_monitor", HOME / "three_ds_monitor.py")
trace = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(trace)
WORK = Path(os.environ['LOCALAPPDATA']) / 'Codex3D3S' / 'APIViewer' / 'reader'
VENDOR = Path(r'C:\Tonglei Civil\3D3S Design 2024\ACAD18_X64')
ACAD = Path(r'C:\Program Files\Autodesk\AutoCAD 2018\acad.exe')
DLL = HOME / 'Codex3D3S.dll'
DIGEST = 'a5c41f51169849a43c6302c50540296db9686af7320bfb3fc1f08063358a2baa'
CMD = 'CX3DSAPI24'
READER = WORK / 'ActiveReader.exe'


def require(ok, msg):
    if not ok:
        raise RuntimeError(msg)


def compile_reader():
    src = HOME / 'ActiveReader.cs'
    compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    libs = [VENDOR / n for n in ('tj3d3sApi.dll', 'Newtonsoft.Json.dll', 'RabbitMQ.Client.dll')]
    if not READER.exists() or READER.stat().st_mtime < max(p.stat().st_mtime for p in [src]+libs):
        subprocess.run([compiler,'/nologo','/platform:x64','/r:System.Runtime.dll',
                        *['/r:'+str(p) for p in libs],'/out:'+str(READER),src],check=True,timeout=30)


def reader(*args, timeout=20, model=''):
    if trace.enabled():
        return trace.reader(READER,model,args,timeout)
    proc = subprocess.run([READER, *map(str,args)], capture_output=True, text=True, encoding='utf8', timeout=timeout)
    require(proc.returncode == 0, proc.stderr.strip() or '读取进程异常退出。')
    return [json.loads(s) for s in proc.stdout.splitlines()]


def connected(p):
    return any(c.status == psutil.CONN_ESTABLISHED and c.raddr == ('127.0.0.1',5672)
               for c in p.net_connections(kind='tcp4'))


def acad_processes():
    return [p for p in psutil.process_iter(['name']) if (p.info['name'] or '').lower()=='acad.exe']


def active(app, p, path):
    require(p.is_running() and win32process.GetWindowThreadProcessId(app.HWND)[1]==p.pid,
            'AutoCAD 进程已变化。')
    doc = app.ActiveDocument
    require(Path(doc.FullName)==path and app.GetAcadState().IsQuiescent and doc.GetVariable('CMDACTIVE')==0,
            '活动图已变化或命令行忙，请在当前操作结束后接入。')
    return doc


def snapshot(doc):
    before = (doc.Saved,doc.GetVariable('DBMOD'),doc.ReadOnly)
    ents = {int(e.Handle,16):e.ObjectName for e in doc.ModelSpace}
    require('AcDbZombieEntity' not in ents.values(),'发现代理对象，请核对 3D3S 模块加载状态，勿保存异常图纸。')
    require(before==(doc.Saved,doc.GetVariable('DBMOD'),doc.ReadOnly),'读取时图纸状态发生变化。')
    return dict(saved=bool(before[0]),dbmod=before[1],readonly=bool(before[2]),
                cmdactive=doc.GetVariable('CMDACTIVE'),entities=dict(Counter(ents.values()))),ents


def command(doc):
    # 只查询 CAD 命令表，在工作目录记录返回值，不写 DWG 变量。
    f = WORK / ('command-%s.txt' % os.getpid())
    stamp = str(time.time_ns())
    doc.SendCommand(f'((lambda (f) (prin1 (list "{stamp}" (getcname "{CMD}") (getcname "tj3d3sApi")) f) (close f) (princ)) (open "{f.as_posix()}" "w"))\r')
    s = f.read_text(encoding='ascii').upper()
    require(stamp in s,'未收到当前命令表。')
    if '"_TJ3D3SAPI"' in s:
        return 'tj3d3sApi'
    if '"_'+CMD+'"' in s:
        return CMD


def ensure_entry(app,p,path):
    cmd=command(active(app,p,path))
    if not cmd:
        require(hashlib.sha256(DLL.read_bytes()).hexdigest()==DIGEST,'加载模块与已核验版本不一致，已停止。')
        print('正在通过 AutoCAD NETLOAD 加载 '+str(DLL),file=sys.stderr,flush=True)
        active(app,p,path).SendCommand(f'(command "_.NETLOAD" "{DLL.as_posix()}")\r')
        cmd=command(active(app,p,path))
        require(cmd,'未注册接入命令，请核对 NETLOAD 的加载结果。')
    return cmd


def validate(rows,pid,ents):
    def group(stage):
        return [r['data'] for r in rows if r['stage']==stage]
    def one(stage):
        result=group(stage)
        require(len(result)==1,'响应缺失或重复 '+stage)
        return result[0]
    require(one('connected')==pid and one('finished') is True,'本轮接口未完整结束。')
    for kind,cls in [('node','MyNode'),('unit','MyUnit'),('load_case',None)]:
        ids=one(kind+'_ids')
        require(Counter(ids)==Counter(row['ID'] for row in group(kind)) and len(ids)==len(set(ids)),
                kind+' 的 ID 清单与明细不一致。')
        if cls:
            require(set(ids)=={h for h,n in ents.items() if n==cls},cls+' 与活动图实体句柄不一致。')
    nodes={n['ID']:n for n in group('node')}
    sections=Counter()
    def coords(q):
        return [q[k] for k in 'XYZ']
    for u in group('unit'):
        label='杆件 '+str(u['ID'])
        for key,point in [('i','start'),('j','end')]:
            require(u[key] in nodes and math.dist(coords(nodes[u[key]]['point']),coords(u[point])) < 1e-5,
                    label+' 的端点与节点不一致。')
        require(u['i']!=u['j'] and u['section']['ID']>=0 and u['section']['Name'],label+' 的连接或截面信息无效。')
        sections[u['section']['Name']]+=1
    fixed=sum(all(n['restraint']['Type'+k]=='Rigidity' for k in ('1','2','3','R1','R2','R3')) for n in nodes.values())
    return dict(nodes=len(nodes),units=len(group('unit')),boards=len(one('board_ids')),fixed_6dof=fixed,
                sections=dict(sections),load_cases=group('load_case'))


def run(args):
    targets=acad_processes()
    require(targets,'没有运行中的 AutoCAD。请先正常打开 3D3S 模型。')
    require(len(targets)==1 or args.pid,'有多个实例，须明确指定 --pid 并核对路径。')
    require(not any(connected(q) for q in targets),'已有 CAD 正在连接消息服务，未中断或重复激活。')
    app=win32com.client.GetActiveObject('AutoCAD.Application.22')
    hwnd=int(app.HWND)
    pid=win32process.GetWindowThreadProcessId(hwnd)[1]
    require(pid==(args.pid or targets[0].pid),'COM 指向其他窗口，未发命令。')
    p=psutil.Process(pid)
    require(Path(p.exe())==ACAD and app.Caption.startswith('3D3S Design 2024.3'),'宿主或版本不符。')
    path=Path(app.ActiveDocument.FullName)
    require(path.is_absolute() and path.is_file() and path.suffix.lower()=='.dwg','请使用有完整路径的活动 DWG。')
    require(not args.expect or path==Path(args.expect).resolve(),'指定文件与活动图不符。')
    doc=active(app,p,path)
    with trace.Call(pid,path,'COM','读取','GetStatus','读取活动图状态与图元') as call:
        before,ents=snapshot(doc)
        call.result=before
    result=dict(file=str(path),pid=pid,before=before)
    if args.status:
        return result
    WORK.mkdir(exist_ok=True,parents=True)
    compile_reader()
    reader('--idle')
    with trace.Call(pid,path,'COM','连接','EnsureEntry','检查或加载只读接入入口') as call:
        cmd=ensure_entry(app,p,path)
        call.result={'entry':cmd}
    result['entry']=cmd
    require(not any(connected(q) for q in acad_processes()),'已有 CAD 使用消息服务。')
    with trace.Call(pid,path,'COM','连接','PostCommand','等待目标进程接入消息服务',{'command':cmd}) as call:
        active(app,p,path).PostCommand(cmd+'\r')
        end=time.monotonic()+30
        while not connected(p):
            require(time.monotonic()<end,'未观察到目标实例连接原厂接口，请核对 CAD 命令行，未重发。')
            time.sleep(.15)
        time.sleep(.5)
        require(not any(connected(q) for q in acad_processes() if q!=p),'检测到多个实例连接消息服务。')
        call.result={'connected':True}
    rows=reader(pid,hwnd,model=path,timeout=max(90,30+len(ents)*.3))
    end=time.monotonic()+15
    while True:
        try:
            doc=active(app,p,path)
            if not connected(p):
                break
        except Exception:
            pass
        require(time.monotonic()<end,'尚未确认 CAD 恢复空闲。')
        time.sleep(.25)
    reader('--idle')
    with trace.Call(pid,path,'COM','读取','Validate','核对活动图与读取结果') as call:
        after,final_ents=snapshot(doc)
        require(ents==final_ents and before==after,'接入前后图元或图纸状态有变化，请核对。')
        result.update(after=after,summary=validate(rows,pid,ents),finished=True,queue_idle=True)
        call.result=result['summary']
    if args.full:
        result['records']=rows
    return result


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--expect',help='指定预期活动 DWG 的完整路径')
    parser.add_argument('--pid',type=int,help='要求 COM 窗口与此进程相符')
    parser.add_argument('--status',action='store_true',help='仅查看当前文档和图元，不加载模块')
    parser.add_argument('--full',action='store_true',help='输出节点、杆件和工况的全量 JSON 记录')
    args=parser.parse_args()
    lock=win32event.CreateMutex(None,False,r'Local\TJ3D3S_Read_Test_2024')
    try:
        require(win32api.GetLastError()!=winerror.ERROR_ALREADY_EXISTS,'另一次接入仍在运行。')
        with trace.Call(args.pid or 0,'','COM','读取','ConnectWorkflow','读取当前 3D3S 模型',{'statusOnly':args.status,'full':args.full}) as job:
            reply=run(args)
            job.meta.update(pid=reply['pid'],model=Path(reply['file']).name)
            job.result=reply.get('summary',reply.get('before'))
            print(json.dumps(reply,ensure_ascii=False,indent=2))
    except Exception as err:
        print('接入未通过检查。',err,file=sys.stderr)
        sys.exit(1)
