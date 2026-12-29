"""Loopback SDK smoke test for Windows. No real lighting, driver or OpenRGB required."""
import os
from pathlib import Path
import socketserver
from struct import pack, unpack
import subprocess
import tempfile
import threading

ROOT = Path(__file__).resolve().parents[1]
FLAGS = subprocess.CREATE_NO_WINDOW


def text(s):
    data = s.encode() + b'\0'
    return pack('<H', len(data)) + data


def mode(name, brightness=None):
    dim = brightness is not None
    return text(name) + pack('<12IH', 0, 16 if dim else 0, 0, 0, 0, 100 if dim else 0,
                             0, 0, 0, brightness or 0, 0, int(name == 'Direct'), 0)


class Device:
    def __init__(self, name, modes):
        self.name, self.modes, self.active = name, modes, 0
        self.colors = pack('<2I', 0x112233, 0x443322)

    def state(self):
        return self.active, tuple(self.modes), self.colors

    def data(self):
        desc = pack('<I', 5) + text(self.name) + text('test') * 5
        desc += pack('<Hi', len(self.modes), self.active) + b''.join(self.modes)
        desc += pack('<H', 1) + text('zone') + pack('<4IH', 1, 2, 2, 2, 0)
        desc += pack('<H', 2) + (text('led') + pack('<I', 1)) * 2
        desc += pack('<H', 2) + self.colors
        return pack('<I', len(desc) + 4) + desc


class SDK(socketserver.StreamRequestHandler):
    def handle(self):
        server = self.server
        server.connections += 1
        devices = server.devices[:]
        if server.connections == 3:
            devices.pop(1)
        if server.connections >= 3:
            devices.reverse()
        while True:
            header = self.rfile.read(16)
            if not header:
                return
            magic, idx, kind, length = unpack('<4sIII', header)
            assert magic == b'ORGB'
            data = self.rfile.read(length)
            device = devices[idx]
            if kind == 40:
                assert data == pack('<I', 3)
                reply = pack('<I', 2 if server.case == 'old' else 4)
            elif kind == 50:
                assert data.endswith(b'\0')
                continue
            elif kind == 0:
                reply = pack('<I', len(devices))
            elif kind == 1:
                assert data == pack('<I', 3)
                reply = device.data()
                if server.case == 'bad':
                    reply = reply[:-1]
            elif kind in (1050, 1101):
                assert unpack('<I', data[:4])[0] == len(data)
                server.writes.append((server.connections, device.name, kind))
                if kind == 1101:
                    device.active = unpack('<i', data[4:8])[0]
                    device.modes[device.active] = data[8:]
                else:
                    assert data[4:6] == pack('<H', 2) and len(data) == 14
                    device.colors = data[6:]
                continue
            else:
                raise ValueError(kind)
            self.wfile.write(pack('<4sIII', magic, idx, kind, len(reply)) + reply)


def test_openrgb():
    compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    with tempfile.TemporaryDirectory() as tmp:
        exe = Path(tmp) / 'RgbHarness.exe'
        subprocess.run([compiler, '/nologo', '/codepage:65001', '/out:' + str(exe),
                        ROOT / 'OpenRgb.cs', ROOT / 'tests/RgbHarness.cs'],
                       creationflags=FLAGS, check=True)
        for case in ('ok', 'bad', 'old'):
            with socketserver.TCPServer(('127.0.0.1', 0), SDK) as server:
                server.devices = [Device('keyboard', [mode('Static'), mode('Off')]),
                                  Device('mouse', [mode('Direct')]),
                                  Device('strip', [mode('Wave', 76)]),
                                  Device('pad', [mode('Wave'), mode('Direct')]),
                                  Device('unsupported', [mode('Rainbow')]),
                                  Device('asleep', [mode('Off')]),
                                  Device('identical', [mode('Direct')]),
                                  Device('identical', [mode('Direct')])]
                server.writes, server.connections, server.case = [], 0, case
                before = [d.state() for d in server.devices]
                thread = threading.Thread(target=server.serve_forever, args=(.03,), daemon=True)
                thread.start()
                try:
                    subprocess.run([exe, str(server.server_address[1]), 'ok' if case == 'ok' else 'reject'],
                                   check=True, timeout=9, creationflags=FLAGS)
                finally:
                    server.shutdown()
                    thread.join(2)
                assert [d.state() for d in server.devices] == before
                if case == 'ok':
                    assert server.connections == 4
                    assert server.writes == [(1, 'keyboard', 1101), (1, 'mouse', 1050), (1, 'strip', 1101),
                                             (1, 'pad', 1101), (1, 'pad', 1050),
                                             (3, 'pad', 1050), (3, 'pad', 1101),
                                             (3, 'strip', 1101), (3, 'keyboard', 1101),
                                             (4, 'mouse', 1101), (4, 'mouse', 1050)]
                else:
                    assert not server.writes
                print('PASS', case)


if __name__ == '__main__':
    test_openrgb()
