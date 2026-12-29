"""查看器专用入口。复用受信本地普通接入包，只读当前活动图。"""
import contextlib
import importlib.util
import json
import os
from pathlib import Path
import sys
import time

STAGES = {
    'GetStatus': 'status', 'GetModelSummary': 'summary',
    'GetAllNodeId': 'node_ids', 'GetAllUnitId': 'unit_ids',
    'GetAllBoardId': 'board_ids', 'GetAllLoadCaseId': 'load_case_ids',
    'GetNode': 'node', 'GetUnit': 'unit', 'GetLoadCase': 'load_case',
}
MAX_ID = {'GetNode': 2**63 - 1, 'GetUnit': 2**63 - 1, 'GetLoadCase': 2**31 - 1}


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'JSON 存在重复字段。')
        result[key] = value
    return result


def parse(line):
    request = json.loads(line, object_pairs_hook=unique)
    require(type(request) is dict and set(request) == {'method', 'arguments'}, '请指定 method 和 arguments。')
    method, args = request['method'], request['arguments']
    require(type(method) is str and method in STAGES, '未知或未开放的查询。')
    require(type(args) is dict and set(args) - {'pid'} == ({'id'} if method in MAX_ID else set()),
            '请核对参数。仅单项查询需要 id，pid 可选。')
    if 'pid' in args:
        require(type(args['pid']) is int and 0 < args['pid'] <= 2147483647, 'pid 须为正整数。')
    if 'id' in args:
        minimum = 0 if method == 'GetLoadCase' else 1
        require(type(args['id']) is int and minimum <= args['id'] <= MAX_ID[method], 'id 范围或类型错误。')
    return method, args


def module(path):
    require(path.is_absolute() and path.is_file(), '请在 viewer.local.json 中配置已核验的接入包目录。')
    spec = importlib.util.spec_from_file_location(path.stem, path)
    obj = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(obj)
    return obj


def target(c, session, pid):
    targets = c.acad_processes()
    require(targets, '没有运行中的 AutoCAD，请打开 3D3S 模型。')
    if len(targets) > 1 and not pid:
        raise RuntimeError('有多个 AutoCAD 窗口，请指定 pid。可选进程号为 ' + '、'.join(str(p.pid) for p in targets))
    candidates = [p for p in targets if pid is None or p.pid == pid]
    require(len(candidates) == 1, '指定的 AutoCAD 进程不存在。')
    p = candidates[0]
    require(Path(p.exe()) == c.ACAD and p.is_running(), '目标宿主不符或已退出。')
    if session and session.linked(p):
        app = session.application(p, None)
    else:
        app = c.win32com.client.GetActiveObject('AutoCAD.Application.22')
    hwnd = int(app.HWND)
    require(c.win32process.GetWindowThreadProcessId(hwnd)[1] == p.pid, 'COM 指向其他窗口，未发送命令。')
    require(app.Caption.startswith('3D3S Design 2024.3'), '请核对 3D3S 版本。')
    path = Path(app.ActiveDocument.FullName)
    require(path.is_absolute() and path.is_file() and path.suffix.lower() == '.dwg', '请使用有完整路径的活动 DWG。')
    return p, hwnd, app, path


def verify_recovery(c, p, app, path, before):
    issues = []
    deadline = time.monotonic() + 15
    while True:
        try:
            c.active(app, p, path)
            if not c.connected(p):
                break
        except Exception:
            pass
        if time.monotonic() >= deadline:
            issues.append('尚未确认 CAD 恢复空闲。')
            break
        time.sleep(.25)
    try:
        c.reader('--idle')
    except Exception as ex:
        issues.append('队列检查失败。' + str(ex))
    try:
        require(before == c.snapshot(c.active(app, p, path)), '接入前后图元或图纸状态有变化，请核对。')
    except Exception as ex:
        issues.append('图纸复核失败。' + str(ex))
    require(not issues, ' '.join(issues))


def read_api(c, p, hwnd, app, path, method, args, before):
    def idle():
        require(not any(c.connected(q) for q in c.acad_processes()), '已有 CAD 使用消息服务，未重复激活。')

    idle()
    c.WORK.mkdir(exist_ok=True, parents=True)
    c.compile_reader()
    c.reader('--idle')
    entry = c.ensure_entry(app, p, path)
    require(entry in ('tj3d3sApi', 'CX3DSAPI24'), '接入入口不在允许列表。')
    idle()
    command_args = [p.pid, hwnd, method]
    if method in MAX_ID:
        command_args.append(args['id'])
    c.active(app, p, path).PostCommand(entry + '\r')
    deadline = time.monotonic() + 30
    while not c.connected(p):
        require(time.monotonic() < deadline, '未观察到目标进程连接，未重发。请核对命令行。')
        time.sleep(.15)
    time.sleep(.5)
    require(not any(c.connected(q) for q in c.acad_processes() if q != p), '多个实例连接消息服务，停止查询。')
    try:
        rows = c.reader(*command_args, timeout=45)
    except Exception as original:
        try:
            verify_recovery(c, p, app, path, before)
        except Exception as recovery:
            raise RuntimeError(f'{original}；接入后复核也未通过。{recovery}') from original
        raise
    verify_recovery(c, p, app, path, before)

    def one(stage):
        values = [row['data'] for row in rows if row['stage'] == stage]
        require(len(values) == 1, '响应缺失或重复 ' + stage)
        return values[0]

    require(one('connected') == p.pid and one('finished') is True, '会话连接或 Finish 状态不符。')
    value = one(STAGES[method])
    if method in MAX_ID:
        require(value['ID'] == args['id'], '返回的编号与查询不符。')
    return value


def query(c, session, method, args):
    p, hwnd, app, path = target(c, session, args.get('pid'))
    before = c.snapshot(c.active(app, p, path))
    data = before[0]
    if method != 'GetStatus':
        data = read_api(c, p, hwnd, app, path, method, args, before)
    return dict(ok=True, data=data, model=path.name, pid=p.pid)


def run(method, args):
    os.environ['THREE_DS_MONITOR_TRACE'] = '0'
    config = Path(__file__).resolve().parents[1] / 'viewer.local.json'
    settings = {}
    if config.exists():
        try:
            settings = json.loads(config.read_text(encoding='utf-8-sig'))
            require(isinstance(settings,dict), '本地配置格式错误')
        except (ValueError,OSError):
            raise RuntimeError('无法读取本机配置 viewer.local.json。')
    here = Path(__file__).resolve().parent
    adapter_dir = Path(settings.get('connectDir') or here)
    c = module(adapter_dir / 'connect.py')
    session = module(Path(settings['v2Dir']) / 'startup' / 'session.py') if settings.get('v2Dir') else None
    lock = c.win32event.CreateMutex(None, False, r'Local\TJ3D3S_Read_Test_2024')
    try:
        require(c.win32api.GetLastError() != c.winerror.ERROR_ALREADY_EXISTS, '其他接入任务仍在运行。')
        return query(c, session, method, args)
    finally:
        lock.Close()


if __name__ == '__main__':
    try:
        line = sys.stdin.buffer.readline(8193)
        require(len(line) <= 8192, '输入过长。')
        with contextlib.redirect_stdout(sys.stderr):
            result = run(*parse(line.decode('utf-8-sig')))
        output = json.dumps(result, ensure_ascii=False, allow_nan=False)
    except Exception as ex:
        output = json.dumps(dict(ok=False, error=str(ex) or type(ex).__name__), ensure_ascii=False)
    sys.stdout.buffer.write((output + '\n').encode('utf-8', errors='replace'))
