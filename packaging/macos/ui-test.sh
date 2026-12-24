# Part of smoke-test.sh: real clicks, shortcuts and menus through the Mac's accessibility interface.
# That also proves that VoiceOver can read the window.

# ui <pid> windows | texts | key <letter> | type <text> | press <button> | menus | menu <menu> <item> | icon
ui() {
  osascript - "$@" <<'S'
-- Everything a screen reader would read out, one line per element. Asks for all children at once, which is much faster.
on texts(parent)
  set out to ""
  tell application "System Events"
    set {roles, names, vals, infos} to {role, name, value, description} of UI elements of parent
    repeat with i from 1 to count of roles
      set t to ""
      repeat with x in {item i of names, item i of vals, item i of infos}
        try
          if contents of x is not missing value and (contents of x as text) is not "" then set t to t & " | " & (contents of x as text)
        end try
      end repeat
      if item i of roles is not "AXGroup" then set out to out & item i of roles & t & linefeed
      if item i of roles is not in {"AXMenuBar", "AXStaticText", "AXImage"} then set out to out & my texts(UI element i of parent)
    end repeat
  end tell
  return out
end texts

on press(parent, wanted)
  tell application "System Events"
    set {roles, names, infos} to {role, name, description} of UI elements of parent
    repeat with i from 1 to count of roles
      if item i of roles is "AXButton" and wanted is in {item i of names, item i of infos} then
        ignoring application responses
          click UI element i of parent
        end ignoring
        return true
      end if
      if item i of roles is not in {"AXMenuBar", "AXStaticText", "AXImage"} and my press(UI element i of parent, wanted) then return true
    end repeat
  end tell
  return false
end press

on run argv
  set what to item 2 of argv
  tell application "System Events"
    set p to first process whose unix id is ((item 1 of argv) as integer)
    if what is "windows" then return count of windows of p
    if what is "key" or what is "type" then
      set frontmost of p to true
      delay 0.3
      if what is "key" then
        keystroke (item 3 of argv) using command down
      else
        keystroke (item 3 of argv)
      end if
      return
    end if
    if what is "menus" then
      set out to ""
      repeat with b in menu bar items of menu bar 1 of p
        set out to out & name of b & ": "
        repeat with i in menu items of menu 1 of b
          try
            if name of i is not missing value and name of i is not "" then set out to out & name of i & ", "
          end try
        end repeat
        set out to out & linefeed
      end repeat
      return out
    end if
    if what is "menu" then
      set frontmost of p to true
      ignoring application responses
        click menu item (item 4 of argv) of menu 1 of menu bar item (item 3 of argv) of menu bar 1 of p
      end ignoring
      return
    end if
    if what is "icon" then
      ignoring application responses
        click menu bar item 1 of menu bar 2 of p
      end ignoring
      return
    end if
  end tell
  if what is "press" then
    if my press(p, item 3 of argv) then return "pressed"
    error "no button " & (item 3 of argv)
  end if
  return my texts(p)
end run
S
}
shot() { sleep "${2:-1}"; screencapture -x "$shots/$1.png" || true; }
ui_fail() { shot FAILED 0; echo "-- in the window:"; ui "$win" texts || true; fail "$1"; }
# see <text> [seconds]: waits until the window shows the text
see() { for _ in $(seq 1 "${2:-15}"); do ui "$win" texts 2>/dev/null | grep -qF -- "$1" && return 0; sleep 0.5; done; ui_fail "the window does not show '$1'"; }
await() { for _ in $(seq 1 40); do eval "$2" && return 0; sleep 0.5; done; ui_fail "$1"; }
dock() { lsappinfo info -only ApplicationType "$(lsappinfo find pid="$win")" | grep -o 'Foreground\|UIElement'; }
dark() { osascript -e "tell application \"System Events\" to tell appearance preferences to set dark mode to $1"; }

echo "== window"
open "$app"
win=$(pgrep -f "FreightDeskManager --background$" || pgrep -f "FreightDeskManager$")
await "the window did not open" '[ "$(ui "$win" windows)" = 1 ]'
await "no Dock icon while the window is open" '[ "$(dock)" = Foreground ]'
see "Ready"
see "1 ready"
shot live-overview
ui "$win" texts
ui "$win" menus | tee "$work/menus"
grep -q Avalonia "$work/menus" && fail "the app menu shows the toolkit's name"
for item in "About FreightDesk Manager" "Check for Updates…" "Quit FreightDesk Manager" "Export Logs…" "Close Window" "Copy" "Find in Logs…" "Printers" "Refresh" "Minimize"; do
  grep -qF "$item" "$work/menus" || fail "no menu item $item"
done

echo "== printers"
ui "$win" key 2
see "Test Label Printer"
nc -l 127.0.0.1 9100 > "$work/label" &
sleep 1
ui "$win" press "Test Print"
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

echo "== close, reopen, stop and start"
ui "$win" key w
await "Command-W did not close the window" '[ "$(ui "$win" windows)" = 0 ]'
await "the Dock icon stayed after closing" '[ "$(dock)" = UIElement ]'
shot closed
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
osascript -e 'tell application "System Events" to key code 53'
ui "$win" key q
await "Command-Q did not quit the second window" '! kill -0 "$live" 2>/dev/null'
grep -h "Window ready" "$HOME/Library/Application Support/FreightDesk/Manager/logs/"*.log "$work/data/window/logs/"*.log
