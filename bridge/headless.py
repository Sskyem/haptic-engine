"""Run Switch2Connect discovery with an inherited, private control channel."""
import logging
import os
import sys
import threading
import time

# Reserve the original stdout for control messages, including during imports.
wire = sys.stdout
sys.stdout = sys.stderr
sys.coinit_flags = 0
os.environ["HAPTIC_ENGINE_BRIDGE"] = "1"

import haptic_engine_bridge as bridge
from controller import PRO_CONTROLLER2_PID
from discoverer import start_discoverer
from config import CONFIG
from driver_install_helper import get_usbip_status

class DiscoveryStatus(logging.Handler):
    def emit(self, record):
        message = record.getMessage()
        if message.startswith("Found pairing device"):
            state = "pairing"
        elif message.startswith("Found already paired device"):
            state = "connecting"
        elif message.startswith(("Bluetooth scanner error:", "Wireless discovery route failed")):
            state = "scanner-error"
        elif message.startswith("Unable to initialize device"):
            state = "link-error"
        elif message.startswith("No Bluetooth radio present"):
            state = "no-radio"
        else:
            return
        print(f"HE1 bluetooth {state}", file=wire, flush=True)

def main():
    if "--check" in sys.argv:
        return
    CONFIG.driver_type = "USBIP"
    CONFIG.usbip_sim_mode = "Switch2"
    CONFIG.simulation_mode = "Switch2"
    CONFIG.wired_auto_scan_enabled = False
    CONFIG.wired_usb_enabled = False
    CONFIG.power_saving_mode = "Off"
    quit_event = threading.Event()

    def driver_status():
        try:
            state = get_usbip_status().state
        except Exception:
            state = "unknown"
        print(f"HE1 usbip {state}", file=wire, flush=True)

    threading.Thread(target=driver_status, daemon=True).start()
    bridge._pro2_pid = PRO_CONTROLLER2_PID

    def commands():
        try:
            for line in sys.stdin:
                if line.strip() == "HE1 quit":
                    break
                response = bridge.handle(line.encode("ascii", "ignore"))
                if response:
                    print(response.decode("ascii"), file=wire, flush=True)
        finally:
            bridge.handle(b"HE1 idle")
            time.sleep(.075)
            quit_event.set()

    logging.getLogger("discoverer").addHandler(DiscoveryStatus())
    threading.Thread(target=commands, daemon=True).start()
    # Keep WinRT discovery on its own thread, as in the upstream GUI.
    # Imports such as pythoncom may initialize COM on the main thread.
    def discover():
        try:
            start_discoverer(None, quit_event)
        finally:
            quit_event.set()

    worker = threading.Thread(target=discover, name="Switch2-Bluetooth")
    worker.start()
    worker.join()

if __name__ == "__main__":
    main()
