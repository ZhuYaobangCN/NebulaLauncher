namespace NebulaLauncher.Maintenance;

internal static class UninstallCompletion
{
    internal static bool MayCleanUserData(bool originalUser, bool elevated, int? uninstallerExitCode,
        bool programRemoved, bool processesExited) => originalUser && !elevated &&
        uninstallerExitCode == 0 && programRemoved && processesExited;
}
