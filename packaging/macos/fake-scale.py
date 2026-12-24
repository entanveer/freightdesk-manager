"""Pretends to be a serial scale: sends 12.40 lb five times a second on a new terminal device, whose path goes in argv[1]."""
import os, pty, sys, time, tty

master, slave = pty.openpty()
tty.setraw(slave)
os.set_blocking(master, False)
with open(sys.argv[1], "w") as f:
    f.write(os.ttyname(slave))
while True:
    try:
        os.write(master, b"  12.40 lb\r\n")
    except BlockingIOError:
        pass  # nobody is reading
    time.sleep(0.2)
