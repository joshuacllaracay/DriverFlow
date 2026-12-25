using System.Security.AccessControl;
using System.Security.Principal;

namespace DriverFlow.Windows.Security;

/// <summary>
/// Decides whether a folder is safe to start an elevated program from: it must be inside Program
/// Files, and only administrators and Windows itself may change it or anything in it.
/// </summary>
public static class InstallLocationGuard
{
    private const FileSystemRights WriteRights =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes
        | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    // Generic rights are not mapped to specific ones in every stored entry.
    private const int GenericWriteOrAll = 0x40000000 | 0x10000000;

    private static readonly HashSet<SecurityIdentifier> Trusted =
    [
        new(WellKnownSidType.LocalSystemSid, null),
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"), // TrustedInstaller
    ];

    /// <summary>Returns null when the folder is safe, otherwise the reason it is not.</summary>
    public static string? FindProblem(string folder)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!full.StartsWith(programFiles + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return "This copy is not installed in Program Files.";

            for (var parent = full; parent.Length > programFiles.Length; parent = Path.GetDirectoryName(parent)!)
            {
                if (FindProblem(new DirectoryInfo(parent)) is { } problem) return problem;
            }

            foreach (var entry in new DirectoryInfo(full).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                if (FindProblem(entry) is { } problem) return problem;
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SystemException)
        {
            return "The permissions of the installation folder could not be checked.";
        }
    }

    public static string? FindProblem(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return $"{entry.Name} is redirected to another location.";
        FileSystemSecurity security = entry is DirectoryInfo directory
            ? directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            : ((FileInfo)entry).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        return FindProblem(entry.Name, security);
    }

    internal static string? FindProblem(string name, FileSystemSecurity security)
    {
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !Trusted.Contains(owner))
            return $"{name} is not owned by an administrator.";

        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || Trusted.Contains((SecurityIdentifier)rule.IdentityReference)) continue;
            // CREATOR OWNER entries apply to new children only, and only trusted accounts can create those.
            if (rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)) continue;
            if ((rule.FileSystemRights & WriteRights) != 0 || ((int)rule.FileSystemRights & GenericWriteOrAll) != 0)
                return $"{name} can be changed without administrator rights.";
        }

        return null;
    }
}
