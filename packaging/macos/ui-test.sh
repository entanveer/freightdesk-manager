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
ui_fail() { shot FAILED 0; cat "$work/slow" 2>/dev/null || true; echo "-- the app is busy with:"; sudo sample "$win" 2 -mayDie -file "$work/busy" >/dev/null 2>&1 || true; sudo cat "$work/busy" 2>/dev/null | awk "/Thread_/ { n++ } n == 1" | cut -c1-200 | tail -45 || true; echo "-- in the window:"; ui "$win" texts || true; fail "$1"; }
# see <text> [seconds]: waits until the window shows the text
see() { for _ in $(seq 1 "${2:-15}"); do ui "$win" texts 2>/dev/null | grep -qF -- "$1" && return 0; sleep 0.5; done; ui_fail "the window does not show '$1'"; }
await() { for _ in $(seq 1 40); do eval "$2" && return 0; sleep 0.5; done; ui_fail "$1"; }
menus_shown() { await "the menus are not at the top of the screen $1" '[ "$(ui "$win" menu-bar)" = ours ]'; }
dock() { lsappinfo info -only ApplicationType "$(lsappinfo find pid="$win")" | grep -o 'Foreground\|UIElement'; }
dark() { osascript -e "tell application \"System Events\" to tell appearance preferences to set dark mode to $1"; }

echo "== login"
# What macOS does when somebody logs in after a restart: nothing of the app runs or is in the disk cache,
# and launchd starts everything it finds in the LaunchAgents folder.
window="gui/$(id -u)/online.freightdesk.manager.window"
launchctl bootout "$agent"
launchctl bootout "$window" || true
pkill -f "FreightDeskManager( --background)?$" || true # the copy the installer opened does not belong to the login job
wait_for "the app did not stop" '! curl -fs http://localhost:24444/health >/dev/null && ! pgrep -f "FreightDeskManager( --background)?$" >/dev/null'
sudo purge
began=$SECONDS
launchctl bootstrap "gui/$(id -u)" /Library/LaunchAgents 2>/dev/null || true # complains about jobs of others that already run
wait_for "nothing answers on port 24444 after login" 'curl -fs http://localhost:24444/health >/dev/null'
echo "port 24444 answers $((SECONDS - began)) s after login"
node -e '
  const page = new WebSocket("ws://localhost:24444");
  page.onopen = () => page.send("loadprinters");
  page.onmessage = ({ data }) => { if (data.includes("Test Label Printer")) { console.log("a page gets the printers after login"); process.exit(0); } };
  setTimeout(() => process.exit(1), 30000);' || fail "a page does not get the printers after login"
wait_for "the menu bar icon did not start at login" 'pgrep -f "FreightDeskManager --background$" >/dev/null'
hidden=$(pgrep -f "FreightDeskManager --background$")
echo "the menu bar icon started $((SECONDS - began)) s after login"
for _ in 1 2 3 4 5 6 7 8; do
  [ "$(ui "$hidden" windows 2>/dev/null || echo 0)" = 0 ] || fail "a window opened at login"
  sleep 1
done
lsappinfo info -only ApplicationType "$(lsappinfo find pid="$hidden")" | grep -q UIElement || fail "a Dock icon appeared at login"
ui "$hidden" icon # also proves that the app answers
shot login
ui "$hidden" icon-menu | tee "$work/login-menu"
grep -q "Service running" "$work/login-menu" || fail "the menu bar icon does not show the connection after login"
osascript -e 'tell application "System Events" to key code 53'

echo "== window"
began=$SECONDS
open "$app"
echo "opened after $((SECONDS - began)) s"
win=$(pgrep -f "FreightDeskManager --background$" || pgrep -f "FreightDeskManager$")
await "the window did not open" '[ "$(ui "$win" windows)" = 1 ]'
await "no Dock icon while the window is open" '[ "$(dock)" = Foreground ]'
menus_shown "after opening it"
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
sent() { grep -qh "Test page sent" "$HOME/Library/Application Support/FreightDesk/Manager/logs/"*.log; }
for _ in 1 2 3 4 5 6 7 8; do sent && break; sleep 1; done
if ! sent && ui "$win" texts | grep -q "| Test Print$"; then # not even started: these Macs can lose a simulated click
  echo "NOTE: the click on Test Print did not arrive, clicking once more"
  ui "$win" press "Test Print on Test Label Printer"
fi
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
menus_shown "after closing and opening it"
ui "$win" menu "File" "Close Window"
await "Close Window in the menu did not close the window" '[ "$(ui "$win" windows)" = 0 ]'
ui "$win" icon-press "Open FreightDesk Manager"
await "the menu bar icon did not open the window" '[ "$(ui "$win" windows)" = 1 ]'
menus_shown "after opening it from the menu bar icon"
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
