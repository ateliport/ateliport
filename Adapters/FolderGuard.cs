using System.Security.AccessControl;
using System.Security.Principal;

namespace RemoteLauncher.Adapters;

static class FolderGuard
{
    /// <summary>Only administrators and Windows itself can change what is in it.</summary>
    public static bool IsWriteProtected(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        const FileSystemRights Writes = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        // SYSTEM, Administrators, TrustedInstaller, and whoever creates a file (only the former can).
        string[] trusted = ["S-1-5-18", "S-1-5-32-544", "S-1-3-0",
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"];
        foreach (FileSystemAccessRule rule in info.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & Writes) != 0
                && !trusted.Contains(rule.IdentityReference.Value)) return false;
        return true;
    }
}
