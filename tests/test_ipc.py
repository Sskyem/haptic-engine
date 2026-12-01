"""Windows-only software tests. No game, Bluetooth device or physical output."""
import ctypes as c
import os
from pathlib import Path
import socket
import sys
import time
import unittest
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "bridge"))
import haptic_engine_bridge as bridge

EVENT = c.WINFUNCTYPE(None, c.c_uint32, c.c_void_p, c.c_void_p)
CHANNEL = c.WINFUNCTYPE(None, c.c_char_p, c.c_uint32, c.c_void_p, c.c_void_p)
REGISTER_EVENT = c.WINFUNCTYPE(c.c_int, c.c_uint32, EVENT, c.c_void_p)
REGISTER_CHANNEL = c.WINFUNCTYPE(c.c_int, c.c_char_p, c.c_uint32, c.c_uint32, c.c_uint32, CHANNEL, c.c_void_p)
LOG = c.WINFUNCTYPE(None, c.c_int, c.c_char_p)


class Init(c.Structure):
    _fields_ = [
        ("name", c.c_char_p), ("game", c.c_char_p), ("version", c.c_uint32), ("pad", c.c_uint32),
        ("log", LOG), ("event", REGISTER_EVENT), ("unregister_event", c.c_void_p),
        ("channel", REGISTER_CHANNEL), ("unregister_channel", c.c_void_p)
    ]


class FloatValue(c.Structure):
    _fields_ = [("type", c.c_uint32), ("pad", c.c_uint32), ("value", c.c_float)]


class FakeController:
    _rumble_scheduler_running = True
    controller_info = SimpleNamespace(product_id=0x2069)
    virtual_controller = SimpleNamespace(loop=None)
    client = SimpleNamespace(is_connected=True)
    sent = []

    def _poke_rumble_scheduler(self, activate=False):
        self.poked = activate

    def _uses_system_bt_single_flight(self):
        return True

    def _native_rumble_send_worker(self, left, right):
        return left, right

    def _dispatch_rumble_coro(self, loop, packet):
        self.sent.append(packet)
        return True


class IntegrationTests(unittest.TestCase):
    def test_native_sdk_callbacks_and_pause(self):
        events, channels = {}, {}
        log = LOG(lambda _type, _msg: None)

        @REGISTER_EVENT
        def event(code, callback, context):
            events[code] = callback, context
            return 0

        @REGISTER_CHANNEL
        def channel(name, index, _type, _flags, callback, context):
            channels[name] = index, callback, context
            return 0

        params = Init(b"Euro Truck Simulator 2", b"eut2", 0, 0, log, event, None, channel, None)
        dll = c.WinDLL(str(ROOT / "dist" / "haptic_ets2.dll"))
        dll.scs_telemetry_init.argtypes = [c.c_uint32, c.POINTER(Init)]
        dll.scs_telemetry_shutdown.restype = None
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as receiver:
            receiver.bind(("127.0.0.1", 38726))
            receiver.settimeout(2)
            self.assertEqual(dll.scs_telemetry_init(0x10001, c.byref(params)), 0)
            try:
                def emit(code):
                    callback, context = events[code]
                    callback(code, None, context)

                emit(4)
                for name, value in ((b"truck.speed", 15), (b"truck.engine.rpm", 1250), (b"truck.input.throttle", .25)):
                    index, callback, context = channels[name]
                    callback(name, index, c.byref(FloatValue(5, 0, value)), context)
                emit(2)
                fields = receiver.recv(512).split()
                self.assertEqual(len(fields), 17)
                self.assertEqual(fields[-1], b"0.2500")
                self.assertEqual(fields[2:5], [b"1", b"1250.0000", b"15.0000"])
                emit(3)
                self.assertEqual(receiver.recv(512).split()[2], b"0")
            finally:
                dll.scs_telemetry_shutdown()

    def test_stereo_and_expired_lease(self):
        controller = FakeController()
        now = time.perf_counter()
        bridge._pro2_pid = 0x2069
        bridge._lease = (bridge.weakref.ref(controller), now + .125, (120, 300, 0, 0, 150, 43, 0, 0))
        self.assertTrue(bridge.tick(controller, SimpleNamespace, now))
        left, right = controller.sent[-1]
        self.assertEqual((left[0].lf_amp, right[0].lf_amp), (300, 43))
        for delta in (.15, .17, .19):
            self.assertTrue(bridge.tick(controller, SimpleNamespace, now + delta))
        self.assertFalse(bridge.tick(controller, SimpleNamespace, now + .21))
        self.assertEqual(vars(controller.sent[-1][0][0]), {})


    def test_udp_bridge_acquire_and_release(self):
        controller = FakeController()
        os.environ["HAPTIC_ENGINE_BRIDGE"] = "1"
        bridge.start(0x2069)
        bridge.register(controller)
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sender:
            sender.settimeout(.2)
            addr = ("127.0.0.1", 38727)
            for i in range(8):
                sender.sendto(b"HE1 idle", addr)
                try:
                    self.assertEqual(sender.recv(128), b"HE1 ready")
                    break
                except TimeoutError:
                    if i == 7:
                        raise
            payload = f"HE1 {bridge._ticks()} 130 69 0 0 0 0 350 77"
            sender.sendto(payload.encode("ascii"), addr)
            self.assertEqual(sender.recv(128), b"HE1 ready")
            self.assertTrue(bridge.tick(controller, SimpleNamespace, time.perf_counter()))
            self.assertEqual(controller.sent[-1][1][0].hf_amp, 77)
            sender.sendto(b"HE1 idle", addr)
            self.assertEqual(sender.recv(128), b"HE1 ready")
            self.assertIsNone(bridge._lease[0])


if __name__ == "__main__":
    unittest.main(verbosity=2)
