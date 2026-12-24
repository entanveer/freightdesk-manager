#!/bin/bash
# Installs the package on this Mac like a customer would, then checks the installed app. For throwaway cloud Macs only.
set -euo pipefail
pkg="$1"
here=$(cd "$(dirname "$0")" && pwd)
shots="$PWD/screenshots"
work=$(mktemp -d)
mkdir -p "$shots"
app="/Applications/FreightDesk Manager.app"
exe="$app/Contents/MacOS/FreightDeskManager"
agent="gui/$(id -u)/online.freightdesk.manager.agent"
fail() { echo "FAILED: $1"; exit 1; }
wait_for() { for _ in $(seq 1 30); do eval "$2" && return 0; sleep 1; done; fail "$1"; }
running() { launchctl print "$agent" 2>/dev/null | grep -q "state = running"; }

echo "== macOS $(sw_vers -productVersion) on $(uname -m)"

# Leftovers of the 2023 app, to prove the installer removes them.
sudo mkdir -p /Library/FreightDeskOnline/1.0.0/FreightDeskOnline.app
sudo ln -sfn /Library/FreightDeskOnline/1.0.0/FreightDeskOnline.app /Applications/FreightDeskOnline.app

sudo installer -pkg "$pkg" -target /
[ -x "$exe" ] || { ls -la /Applications | grep FreightDesk; fail "the app was not installed, or this user may not open it"; }
[ ! -e /Library/FreightDeskOnline ] && [ ! -L /Applications/FreightDeskOnline.app ] || fail "the old app was not removed"
[ "$(lipo -archs "$exe")" = "$(uname -m)" ] || fail "installed the wrong build: $(lipo -archs "$exe")"
codesign --verify --deep --strict "$app" || fail "the signature is broken after installing"

began=$SECONDS
echo "launchd right after installing: $(launchctl print "$agent" | grep -m1 'state =' | xargs), $(ps -axo comm= | grep -E 'xpcproxy|FreightDeskManager' | sort | uniq -c | xargs)"
wait_for "the background part did not start" running
echo "the background part started after $((SECONDS - began)) s"
wait_for "the window did not start" 'pgrep -f "FreightDeskManager --background|FreightDeskManager$" >/dev/null'
wait_for "nothing answers on port 24444" 'curl -fs http://localhost:24444/health'
echo

# A printer on a network port of this Mac, so what is printed can be captured.
ppd=$(find /System/Library/Frameworks/ApplicationServices.framework -name Generic.ppd 2>/dev/null | head -1)
[ -n "$ppd" ] || fail "no generic printer driver on this Mac"
sudo lpadmin -p Test_Label_Printer -E -v socket://127.0.0.1:9100 -P "$ppd"

# A second copy of the background part that may download from a public test site and reads a simulated scale.
python3 "$here/fake-scale.py" "$work/scale" & scale=$!
wait_for "the simulated scale did not start" '[ -s "$work/scale" ]'
FDM_DATADIRECTORY="$work/data" FDM_TEST_SCALE_DEVICE="$(cat "$work/scale")" "$exe" --agent server:port=24555 "download:allowedHosts:20=www.w3.org" logging:level=Debug & second=$!
trap 'kill $scale $second ${live:-} 2>/dev/null || true' EXIT
wait_for "the second copy did not start" 'curl -fs http://localhost:24555/health >/dev/null'
node "$here/smoke-test.mjs" || { cat "$work/data/logs/"*.log; exit 1; }

# Logs in, uses the real window like a person would, then draws every page with sample data.
. "$here/ui-test.sh"
"$exe" --screenshot "$shots/pages"

# launchd repairs a crash of the background part.
old=$(launchctl print "$agent" | awk '$1 == "pid" { print $3; exit }')
kill -9 "$old"
wait_for "launchd did not restart the background part" 'running && [ "$(launchctl print "$agent" | awk "\$1 == \"pid\" { print \$3; exit }")" != "$old" ]'
wait_for "the restarted part does not answer" 'curl -fs http://localhost:24444/health >/dev/null'

sudo installer -pkg "$pkg" -target /
wait_for "the app does not run after installing over itself" 'running && curl -fs http://localhost:24444/health >/dev/null'
if grep -hE -A3 "\[(FTL|ERR)\]" "$HOME/Library/Application Support/FreightDesk/"*/logs/*.log; then fail "the logs contain errors"; fi

kill $second $scale 2>/dev/null || true
sudo bash "$app/Contents/Resources/uninstall.sh"
sleep 2
[ ! -e "$app" ] && ! ls /Library/LaunchAgents/online.freightdesk.* 2>/dev/null || fail "uninstall left files"
! pgrep -x FreightDeskManager && ! launchctl print "$agent" >/dev/null 2>&1 || fail "uninstall left the app running"
! pkgutil --pkgs | grep online.freightdesk || fail "uninstall left the package receipt"
echo "== PASSED on macOS $(sw_vers -productVersion) $(uname -m)"
