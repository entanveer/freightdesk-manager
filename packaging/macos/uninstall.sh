#!/bin/bash
# Removes FreightDesk Manager from this Mac. Runs as root, from the app (About > Uninstall) or with sudo.
# Settings and logs in each person's Library folder stay. Stopping the window comes last: it can end this script too.
people=$(/bin/ps -axo uid=,comm= | /usr/bin/awk '/\/FreightDeskManager$/ { print $1 }' | /usr/bin/sort -u)
/usr/bin/pkill -STOP -x FreightDeskManager # frozen, so it cannot fail over missing files
/bin/rm -rf "/Applications/FreightDesk Manager.app" /Library/LaunchAgents/online.freightdesk.manager.agent.plist /Library/LaunchAgents/online.freightdesk.manager.window.plist
for arch in arm64 x64; do
  /usr/sbin/pkgutil --forget "online.freightdesk.manager.$arch" >/dev/null 2>&1
done
/usr/bin/pkill -KILL -f "FreightDeskManager --agent"
for job in agent window; do
  for uid in $people; do
    /bin/launchctl bootout "gui/$uid/online.freightdesk.manager.$job" 2>/dev/null
  done
done
/usr/bin/pkill -KILL -x FreightDeskManager
exit 0
