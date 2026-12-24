using System.Security.AccessControl;
using System.Security.Principal;

namespace FreightDesk.Manager.Service;

/// <summary>
/// Makes the logs folder and every log file in it readable by Users (2.0.4), so the tray's Logs tab can open the
/// service log. Files written before 2.0.2 carry a protected ACL without Users; the installer's folder ACL does not
/// reach them, so the service (LocalSystem) repairs them at start. Never throws.
/// </summary>
internal static class LogAcl
{
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static int Repair(string logsFolder)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var fixedCount = 0;
        try
        {
            var dir = new DirectoryInfo(logsFolder);
            if (!dir.Exists) return 0;
            var ds = dir.GetAccessControl();
            if (!HasRead(ds.GetAccessRules(true, true, typeof(SecurityIdentifier))))
            {
                ds.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                dir.SetAccessControl(ds);
                fixedCount++;
            }
            foreach (var f in dir.EnumerateFiles("*.log"))
            {
                try
                {
                    var fs = f.GetAccessControl();
                    if (HasRead(fs.GetAccessRules(true, true, typeof(SecurityIdentifier)))) continue;
                    fs.SetAccessRuleProtection(false, false); // inherit the folder ACL again
                    fs.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read, AccessControlType.Allow));
                    f.SetAccessControl(fs);
                    fixedCount++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return fixedCount;
    }

    private static bool HasRead(AuthorizationRuleCollection rules)
    {
        foreach (FileSystemAccessRule r in rules)
            if (r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Equals(Users) &&
                (r.FileSystemRights & FileSystemRights.ReadData) != 0)
                return true;
        return false;
    }
}
