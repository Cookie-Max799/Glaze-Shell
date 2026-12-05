namespace GlazeShell.Core.Applications;

/// <summary>Recognizes known in-shell actions and Windows app identities, never product display names.</summary>
public static class SystemIconCatalog
{
    public static string? Resolve(string? identity, string? windowsDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(identity))
            return null;

        var key = identity.Trim().Replace('\\', '/').ToLowerInvariant();
        const string appsFolder = "shell:appsfolder/";
        if (key.StartsWith(appsFolder, StringComparison.Ordinal))
            key = key[appsFolder.Length..];

        var alias = key switch
        {
            "explorer" or "microsoft.windows.explorer" or "shell:explorer" => "explorer",
            "recycle-bin" or "shell:recyclebinfolder" or "shell:::{645ff040-5081-101b-9f08-00aa002f954e}" or "::{645ff040-5081-101b-9f08-00aa002f954e}" => "recycle-bin",
            "downloads" or "shell:downloads" or "shell:::{374de290-123f-4565-9164-39c4925e467b}" => "downloads",
            "start" => "start",
            "settings" or "ms-settings:" or "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel" => "settings",
            "terminal" or "microsoft.windowsterminal_8wekyb3d8bbwe!app" or "microsoft.windowsterminalpreview_8wekyb3d8bbwe!app" => "terminal",
            "task-manager" => "task-manager",
            "calculator" or "microsoft.windowscalculator_8wekyb3d8bbwe!app" => "calculator",
            "notepad" or "microsoft.windowsnotepad_8wekyb3d8bbwe!app" => "notepad",
            "this-pc" or "shell:mycomputerfolder" or "shell:::{20d04fe0-3aea-1069-a2d8-08002b30309d}" => "this-pc",
            "control-panel" or "shell:controlpanelfolder" => "control-panel",
            "command-prompt" => "command-prompt",
            "powershell" => "powershell",
            "paint" or "microsoft.paint_8wekyb3d8bbwe!app" => "paint",
            "snipping-tool" or "ms-screenclip:" or "microsoft.screensketch_8wekyb3d8bbwe!app" => "snipping-tool",
            "run" => "run",
            "documents" or "shell:personal" => "documents",
            "pictures" or "shell:my pictures" => "pictures",
            "music" or "shell:my music" => "music",
            "videos" or "shell:my video" => "videos",
            "desktop" or "shell:desktop" => "desktop",
            _ => null
        };
        if (alias is not null)
            return alias;

        if (key.Contains('/'))
        {
            var root = windowsDirectory?.TrimEnd('\\', '/').Replace('\\', '/').ToLowerInvariant();
            if (string.IsNullOrEmpty(root) || !key.StartsWith(root + "/", StringComparison.Ordinal))
                return null;

            key = key[(root.Length + 1)..];
            // Only match exact trusted Windows relative paths, not arbitrary binaries sharing these names.
            return key switch
            {
                "explorer.exe" => "explorer",
                "immersivecontrolpanel/systemsettings.exe" => "settings",
                "system32/windowspowershell/v1.0/powershell.exe" or "syswow64/windowspowershell/v1.0/powershell.exe" => "powershell",
                _ when key.StartsWith("system32/", StringComparison.Ordinal) => ResolveExecutable(key[9..]),
                _ when key.StartsWith("syswow64/", StringComparison.Ordinal) => ResolveExecutable(key[9..]),
                _ => null
            };
        }

        return key is "explorer.exe" ? "explorer" : ResolveExecutable(key);
    }

    private static string? ResolveExecutable(string executable) => executable switch
    {
        "systemsettings.exe" => "settings",
        "windowsterminal.exe" or "wt.exe" => "terminal",
        "taskmgr.exe" => "task-manager",
        "calculatorapp.exe" or "calc.exe" => "calculator",
        "notepad.exe" => "notepad",
        "control.exe" => "control-panel",
        "cmd.exe" => "command-prompt",
        "powershell.exe" or "pwsh.exe" => "powershell",
        "mspaint.exe" => "paint",
        "snippingtool.exe" => "snipping-tool",
        _ => null
    };
}