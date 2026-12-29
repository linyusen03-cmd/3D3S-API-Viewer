"""仅向本机 3D3S 查看器发送事件。进程内限长队列，无磁盘缓冲。"""
import atexit
from collections import Counter
import http.client
import json
import os
import re
from pathlib import Path
from queue import Queue, Full
import subprocess
import threading
import time
import uuid

_EVENTS = Queue(maxsize=4096)
_ENABLED = os.getenv('THREE_DS_MONITOR_TRACE') != '0'
_LIMIT = 2 * 1024 * 1024


def _send(event):
    body = json.dumps(event, ensure_ascii=False, allow_nan=False, separators=(',', ':')).encode()
    # 在传送前将 Windows 绝对路径压缩为文件名，避免发送用户目录。
    body = re.sub(rb'(?:[A-Za-z]:[\\/]|\\\\\\\\)[^"\r\n]*[\\/]+', b'', body)
    if len(body) > _LIMIT:
        event = dict(event, response={'truncated': True, 'originalBytes': len(body), 'reason': '事件超过 2 MiB'})
        body = json.dumps(event, ensure_ascii=False, allow_nan=False).encode()
        body = re.sub(rb'(?:[A-Za-z]:[\\/]|\\\\\\\\)[^"\r\n]*[\\/]+', b'', body)
        if len(body) > _LIMIT:
            return
    client = http.client.HTTPConnection('127.0.0.1', 18766, timeout=.45)
    try:
        client.request('POST', '/3d3s/events', body, {
            'X-3D3S-Monitor': '1', 'Content-Type': 'application/json;charset=utf-8',
        })
        reply = client.getresponse()
        if reply.status != 200:
            raise OSError('查看器拒绝事件')
    finally:
        client.close()


def _pump():
    retry = 0
    while True:
        event = _EVENTS.get()
        try:
            if time.monotonic() >= retry:
                _send(event)
        except (OSError, http.client.HTTPException):
            retry = time.monotonic() + .8
        except Exception:
            pass
        finally:
            _EVENTS.task_done()


def _flush():
    end = time.monotonic() + .6
    while _EVENTS.unfinished_tasks and time.monotonic() < end:
        time.sleep(.01)


if _ENABLED:
    try:
        threading.Thread(target=_pump, daemon=True).start()
        atexit.register(_flush)
    except Exception:
        _ENABLED = False


def enabled():
    return _ENABLED


def emit(event):
    if _ENABLED:
        try:
            _EVENTS.put_nowait(event)
        except Full:
            pass


class Call:
    def __init__(self, pid, model, source, method, path, purpose, request=None):
        self.meta = dict(id=uuid.uuid4().hex, source=source, method=method, path=path,
                         purpose=purpose, pid=pid, model=Path(model).name, request=request or {})
        self.result = None
        self.status = '成功'

    def __enter__(self):
        self.start = time.perf_counter()
        emit(dict(self.meta, phase='start', status='执行中'))
        return self

    def __exit__(self, kind, exc, tb):
        try:
            result = self.result
            if exc is not None:
                result = dict(error=str(exc) or kind.__name__, exception=kind.__name__, partial=result)
            emit(dict(self.meta, phase='finish', status='失败' if kind else self.status,
                      elapsedMs=round(1000 * (time.perf_counter() - self.start)), response=result))
        except Exception:
            pass

    def records(self, rows):
        try:
            counts = dict(Counter(row['kind'] for row in rows))
            self.result = dict(counts=counts, records=rows)
            if self.meta['path'] == 'READ' and counts.get('unavailable', 0):
                self.status = '警告'
                self.result['warning'] = f"独立接口有 {counts['unavailable']} 根杆件未返回数据，待 PARSE 从 CHK 补读。"
        except Exception:
            pass


V2 = {
    'SCAN': ('读取', '扫描模型与荷载'), 'GRID': ('修改', '调整柱距'),
    'TUBES': ('修改', '更新杆件截面'), 'SYNC': ('修改', '同步模型数据'),
    'WIND': ('修改', '更新风荷载'), 'SOLVE': ('计算', '执行结构计算'),
    'META': ('读取', '读取工况与组合'), 'BASE': ('读取', '提取支座反力'),
    'CHECK': ('验算', '执行设计验算'), 'READ': ('读取', '提取杆件验算结果'),
    'REPORT': ('验算', '生成计算报告'),
}


def template():
    try:
        config = Path(__file__).with_suffix('.local.json')
        plan = json.loads(config.read_text(encoding='utf-8-sig'))['templatePlan']
        return plan if isinstance(plan, dict) else {}
    except (OSError, ValueError, KeyError, TypeError, RecursionError):
        return {}


TEMPLATE = template()


def operation(pid, model, key):
    method, purpose = V2.get(key, ('读取', '调用扩展模块'))
    request = {'command': 'CXTR' + key}
    if key in TEMPLATE:
        request['templatePlan'] = TEMPLATE[key]
    return Call(pid, model, '.NET', method, key, purpose, request)


def reader(exe, model, args, timeout):
    """保留原 stdout、退出码和超时约定，独立线程持续排空 stderr。"""
    errors = []
    pending = {}
    pid = int(args[0]) if args and str(args[0]).isdigit() else 0

    def forward(pipe):
        with pipe:
            for line in pipe:
                if not line.startswith(b'@3D3S '):
                    errors.append(line.decode('utf8', 'replace'))
                    continue
                try:
                    row = json.loads(line[6:])
                    row['model'] = Path(model).name
                    row.setdefault('pid', pid)
                    if row['phase'] == 'start':
                        pending[row['id']] = (row, time.monotonic())
                    else:
                        pending.pop(row['id'], None)
                    emit(row)
                except Exception:
                    pass

    proc = subprocess.Popen([exe, *map(str, args)], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    pump = threading.Thread(target=forward, args=(proc.stderr,), daemon=True)
    proc.stderr = None  # communicate 只消费 stdout，stderr 已交给 pump。
    try:
        pump.start()
        output = proc.communicate(timeout=timeout)[0]
    except BaseException:
        if proc.poll() is None:
            proc.kill()
        proc.wait()
        raise
    finally:
        if pump.ident is not None:
            pump.join(timeout=.5)
        if not pump.is_alive():
            for row, start in pending.values():
                emit(dict(row, phase='finish', status='失败', elapsedMs=round((time.monotonic()-start)*1000),
                          response={'error': ''.join(errors).strip() or '读取进程中断，未收到结束事件。'}))
    if proc.returncode:
        raise RuntimeError(''.join(errors).strip() or '读取进程异常退出。')
    return [json.loads(line) for line in output.decode('utf8').splitlines()]
