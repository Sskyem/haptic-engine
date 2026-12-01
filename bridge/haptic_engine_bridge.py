"""Receive local haptics in Switch2Connect's existing rumble scheduler."""
import ctypes
import logging
import os
import socket
import threading
import time
import weakref

_log = logging.getLogger(__name__)
_controllers = weakref.WeakSet()
_lock = threading.Lock()
_started = False
_pro2_pid = None
_lease = (None, 0, None)
_ticks = ctypes.windll.kernel32.GetTickCount64
_ticks.restype = ctypes.c_uint64


def start(pro2_pid):
    global _started, _pro2_pid
    if os.environ.get("HAPTIC_ENGINE_BRIDGE") != "1":
        return
    with _lock:
        if not _started:
            _pro2_pid = pro2_pid
            _started = True
            threading.Thread(target=_receive, name="HapticEngineBridge", daemon=True).start()


def register(controller):
    if os.environ.get("HAPTIC_ENGINE_BRIDGE") == "1":
        with _lock:
            _controllers.add(controller)


def _eligible(c):
    return (getattr(c, "_rumble_scheduler_running", False)
            and getattr(c, "virtual_controller", None) is not None
            and _pro2_pid is not None
            and getattr(getattr(c, "controller_info", None), "product_id", None) == _pro2_pid
            and c._uses_system_bt_single_flight()
            and getattr(getattr(c, "client", None), "is_connected", False))


def _receive():
    global _lease
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        try:
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            sock.bind(("127.0.0.1", 38727))
        except OSError:
            _log.exception("Cannot bind Haptic Engine bridge")
            return
        while True:
            try:
                packet, addr = sock.recvfrom(128)
                response = handle(packet)
                if response:
                    sock.sendto(response, addr)
            except ValueError:
                continue
            except OSError:
                _log.exception("Haptic Engine bridge socket failure")
                return


def handle(packet):
    global _lease
    fields = packet.split()
    if not fields or fields[0] != b"HE1":
        return None
    with _lock:
        connected = sorted((c for c in _controllers if _eligible(c)), key=id)
    ref, _, _ = _lease
    owner = ref() if ref is not None else None
    controller = owner if owner in connected else next(iter(connected), None)
    if fields == [b"HE1", b"idle"]:
        _lease = (None, 0, None)
    elif len(fields) == 10 and controller is not None:
        stamp, *frame = map(int, fields[1:])
        if not 0 <= _ticks() - stamp <= 100:
            return None
        if any(not 0 <= frame[i] <= (720 if i % 2 else 511) for i in range(8)):
            return None
        if frame[1] + frame[3] > 720 or frame[5] + frame[7] > 720:
            return None
        _lease = (weakref.ref(controller), time.perf_counter() + 0.125, tuple(frame))
    if controller is not None and (len(fields) == 10 or owner is controller):
        controller._poke_rumble_scheduler(activate=True)
    return b"HE1 ready" if controller is not None else b"HE1 waiting"


def tick(controller, frame_type, now):
    ref, expires, frame = _lease
    owned = ref is not None and ref() is controller and now < expires and _eligible(controller)
    remaining = getattr(controller, "_haptic_engine_silence", 0)
    if not owned and not remaining:
        return False

    controller.rumble_stopped = False
    if now - getattr(controller, "_haptic_engine_last", 0) < .014:
        return True
    if owned:
        left = frame_type(lf_freq=frame[0], lf_amp=frame[1], hf_freq=frame[2], hf_amp=frame[3])
        right = frame_type(lf_freq=frame[4], lf_amp=frame[5], hf_freq=frame[6], hf_amp=frame[7])
    else:
        left = right = frame_type()
    vc = getattr(controller, "virtual_controller", None)
    if vc is None or not _eligible(controller):
        controller._haptic_engine_silence = 0
        return False
    if controller._dispatch_rumble_coro(
        getattr(vc, "loop", None),
        controller._native_rumble_send_worker([left] * 3, [right] * 3)
    ):
        controller._haptic_engine_last = now
        controller._haptic_engine_silence = 3 if owned else remaining - 1
        if not owned and remaining == 1:
            controller._zero_count = 0
            controller._native_window_end = None
    return True