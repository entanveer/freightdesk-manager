# Part of smoke-test.sh: real clicks, shortcuts and menus through the Mac's accessibility interface.
# That also proves that VoiceOver can read the window.

swiftc -O "$here/ui.swift" -o "$work/ui"

# ui <pid> windows | texts | press <name> | menus | menu <menu> <item> | icon | key <letter> | type <text>
ui() {
  local began=$SECONDS result=0
  case "$2" in key|type) ui_script "$@" ;; *) "$work/ui" "$@" ;; esac || result=$?
  [ $((SECONDS - began)) -le 2 ] || echo "   slow: $((SECONDS - began)) s for ${*:2}" >> "$work/slow"
  return $result
}
ui_script() {
  osascript - "$@" <<'S'
on run argv
  set what to item 2 of argv
  tell application "System Events"
    set p to first process whose unix id is ((item 1 of argv) as integer)
    set frontmost of p to true
    delay 0.3
    if what is "key" then keystroke (item 3 of argv) using command down
    if what is "type" then keystroke (item 3 of argv)
  end tell
end run
S
}
# Processor time a program uses while nothing happens, in percent of one core.
idle() {
  python3 - "$1" "${2:-6}" <<'P'
import subprocess, sys, time
def used():
    t = subprocess.check_output(["ps", "-o", "time=", "-p", sys.argv[1]], text=True).strip().split(":")
    return sum(float(x) * 60 ** i for i, x in enumerate(reversed(t)))
a = used(); time.sleep(float(sys.argv[2])); print(round((used() - a) / float(sys.argv[2]) * 100))
P
}
shot() { sleep "${2:-1}"; screencapture -x "$shots/$1.png" || true; }
ui_fail() { shot FAILED 0; cat "$work/slow" 2>/dev/null || true; echo "-- in the window:"; ui "$win" texts || true; fail "$1"; }
# see <text> [seconds]: waits until the window shows the text
see() { for _ in $(seq 1 "${2:-15}"); do ui "$win" texts 2>/dev/null | grep -qF -- "$1" && return 0; sleep 0.5; done; ui_fail "the window does not show '$1'"; }
await() { for _ in $(seq 1 40); do eval "$2" && return 0; sleep 0.5; done; ui_fail "$1"; }
dock() { lsappinfo info -only ApplicationType "$(lsappinfo find pid="$win")" | grep -o 'Foreground\|UIElement'; }
dark() { osascript -e "tell application \"System Events\" to tell appearance preferences to set dark mode to $1"; }

echo "== window"
began=$SECONDS
open "$app"
echo "opened after $((SECONDS - began)) s"
win=$(pgrep -f "FreightDeskManager --background$" || pgrep -f "FreightDeskManager$")
await "the window did not open" '[ "$(ui "$win" windows)" = 1 ]'
await "no Dock icon while the window is open" '[ "$(dock)" = Foreground ]'
see "Ready"
see "1 ready"
shot live-overview
ui "$win" texts
echo "idle: window $(idle "$win") %, background part $(idle "$(pgrep -f "FreightDeskManager --agent$")") % of one core"
ui "$win" menus | tee "$work/menus"
grep -q Avalonia "$work/menus" && fail "the app menu shows the toolkit's name"
for item in "About FreightDesk Manager" "Check for Updates…" "Quit FreightDesk Manager" "Export Logs…" "Close Window" "Copy" "Find in Logs…" "Printers" "Refresh" "Minimize"; do
  grep -qF "$item" "$work/menus" || fail "no menu item $item"
done

echo "== printers"
ui "$win" press "Printers"
see "Test Label Printer"
nc -l 127.0.0.1 9100 > "$work/label" &
sleep 1
ui "$win" press "Test Print on Test Label Printer"
await "the test page was not printed" '[ -s "$work/label" ]'
shot live-printers 0

echo "== scales and logs"
ui "$win" key 3
see "No Scale Connected"
shot live-no-scale
ui "$win" key 4
see "Listening on ws"
ui "$win" key f
ui "$win" type "listening"
sleep 1
ui "$win" texts | grep -q "Window ready" && ui_fail "the log search does not filter"
shot live-logs 0
dark true
shot live-logs-dark 2
ui "$win" key 1
shot live-overview-dark
ui "$win" icon
shot menu-bar-dark
osascript -e 'tell application "System Events" to key code 53'
dark false
sleep 1
ui "$win" icon
shot menu-bar
osascript -e 'tell application "System Events" to key code 53'

echo "== updates"
ui "$win" menu "FreightDesk Manager" "Check for Updates…"
see "up to date" 40
shot update-alert 0
ui "$win" press "OK"
await "the alert did not close" '[ "$(ui "$win" windows)" = 1 ]'

echo "== uninstall question"
ui "$win" press "About"
see "Check for Updates…"
shot live-about 0
ui "$win" press "Uninstall…"
see "Your settings and logs are kept"
shot uninstall-question 0
ui "$win" press "Cancel"
await "the question did not close" '[ "$(ui "$win" windows)" = 1 ]'
[ -x "$exe" ] || fail "Cancel uninstalled the app"
ui "$win" press "Overview"

echo "== close, reopen, stop and start"
ui "$win" key w
await "Command-W did not close the window" '[ "$(ui "$win" windows)" = 0 ]'
await "the Dock icon stayed after closing" '[ "$(dock)" = UIElement ]'
shot closed
echo "idle while closed: window $(idle "$win" 16) % of one core"
open "$app"
await "the window did not come back" '[ "$(ui "$win" windows)" = 1 ]'
launchctl bootout "$agent"
see "Stopped" 40
shot stopped
ui "$win" press "Start"
wait_for "the Start button did not start the background part" running
see "Ready" 40
ui "$win" key q
await "Command-Q did not quit" '! kill -0 "$win" 2>/dev/null'
running || fail "the background part stopped together with the window"

echo "== live scale"
FDM_TRAY_PORT=24555 FDM_DATADIRECTORY="$work/data" "$exe" & live=$!
win=$live
await "the second window did not open" '[ "$(ui "$win" windows 2>/dev/null)" = 1 ]'
see "12.40 lb" 40
shot scale-overview
ui "$win" key 3
see "Stable"
shot scale-live
ui "$win" icon
shot scale-menu
"$work/ui" "$win" icon-menu | tee "$work/icon-menu"
grep -q "no page connected" "$work/icon-menu" && grep -q "Scale: 12.40 lb" "$work/icon-menu" || fail "the menu bar menu shows the wrong status"
osascript -e 'tell application "System Events" to key code 53'
ui "$win" key q
await "Command-Q did not quit the second window" '! kill -0 "$live" 2>/dev/null'
[ ! -f "$work/slow" ] || cat "$work/slow"
grep -h "Window ready" "$HOME/Library/Application Support/FreightDesk/Manager/logs/"*.log "$work/data/window/logs/"*.log
