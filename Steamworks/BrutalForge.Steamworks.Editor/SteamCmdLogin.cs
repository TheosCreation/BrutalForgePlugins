using System.Diagnostics;

namespace BrutalForge.Steamworks.Editor;

/// <summary>Interactive authentication stays inside SteamCMD; the editor never receives credentials.</summary>
public static class SteamCmdLogin
{
    public static async Task SignInAsync(string executable, string account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(CreateStartInfo(executable, account, keepWindowOpen: false))
            ?? throw new InvalidOperationException("SteamCMD sign-in window could not start.");
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            throw;
        }
        if (process.ExitCode != 0) throw new OperationCanceledException("SteamCMD sign-in was cancelled or failed. Upload was not resumed.");
    }

    public static ProcessStartInfo CreateStartInfo(string executable, string account, bool keepWindowOpen = true)
    {
        var path = SteamCmdLocator.ResolveExecutable(executable)
            ?? throw new FileNotFoundException("Select steamcmd.exe before signing in.", executable);
        account = account.Trim();
        if (string.IsNullOrWhiteSpace(account) || account.Any(char.IsWhiteSpace) || account.StartsWith('+'))
            throw new InvalidDataException("Enter your Steam account name before signing in.");
        // Request a fresh password explicitly: retrying +login account alone can reuse a rejected token.
        // Only paths and account names enter this script. The password is read by the separate console.
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        var script = $$"""
            $steamLoginExecutable = {{Literal(path)}}
            $steamLoginAccount = {{Literal(account)}}
            Write-Host 'Sign in to SteamCMD. Enter your Steam password below, then complete Steam Guard in SteamCMD.'
            Write-Host 'After login succeeds, type quit in SteamCMD to continue publishing.'
            $steamLoginSecret = Read-Host 'Steam password' -AsSecureString
            try {
                $steamLoginPassword = [System.Net.NetworkCredential]::new('', $steamLoginSecret).Password
                & $steamLoginExecutable '+@NoPromptForPassword' '0' '+login' $steamLoginAccount $steamLoginPassword
            } finally {
                $steamLoginPassword = $null
                if ($null -ne $steamLoginSecret) { $steamLoginSecret.Dispose() }
            }
            """;
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal
        };
        // Leave the window open so failed sign-ins remain visible. No credentials are saved to a script or command history.
        info.ArgumentList.Add("-NoProfile");
        if (keepWindowOpen) info.ArgumentList.Add("-NoExit");
        foreach (var argument in new[] { "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) })
            info.ArgumentList.Add(argument);
        return info;
    }
}
