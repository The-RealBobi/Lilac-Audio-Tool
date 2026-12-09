using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Level5.AudioTool.Gui;

internal static class FileAssociations
{
    private const string ApplicationName = "Lilac Audio Tool";
    private const string BundleIdentifier = "com.bobi.lat";
    private const string DesktopFile = BundleIdentifier + ".desktop";
    private const string PreviousBundleIdentifier = "io.github.the-realbobi.lilac-audio-tool";
    private const string PreviousDesktopFile = PreviousBundleIdentifier + ".desktop";
    private const string AcbMime = "application/x-cri-acb";
    private const string AwbMime = "application/x-cri-afs2";
    private const string WindowsCapabilities = @"Software\LilacAudioTool\Capabilities";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    private const uint AllRoles = uint.MaxValue;
    private const uint Utf8 = 0x08000100;
    private static readonly string[] Extensions = [".acb", ".awb"];

    internal static bool IsBankPath(string? path) =>
        Array.Exists(Extensions, extension => extension.Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));

    internal static bool CanConfigure => PackagedExecutable is not null &&
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ||
            (OperatingSystem.IsMacOS() && File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Info.plist"))));

    private static string? PackagedExecutable
    {
        get
        {
            string executable = OperatingSystem.IsWindows() ? "AudioTool.Gui.exe" : "AudioTool.Gui";
            string? path = Environment.ProcessPath;
            return path is not null && Path.GetFileName(path) == executable &&
                Directory.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "CriHcaToolRuntime"))
                ? path : null;
        }
    }

    internal static void Register()
    {
        if (PackagedExecutable is not { } executable)
            return;
        if (OperatingSystem.IsWindows())
            RegisterWindows(executable);
        else if (OperatingSystem.IsLinux())
        {
            RegisterLinux(executable);
            SetLinuxDefaults(onlyUnclaimed: true);
        }
        else if (OperatingSystem.IsMacOS() && CanConfigure)
        {
            SetMacDefaults(onlyUnclaimed: true);
        }
    }

    internal static void SetDefault()
    {
        if (PackagedExecutable is not { } executable)
            throw new InvalidOperationException("File associations require a packaged application.");
        if (OperatingSystem.IsWindows())
        {
            RegisterWindows(executable);
            Process.Start(new ProcessStartInfo(
                "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(ApplicationName))
                { UseShellExecute = true })?.Dispose();
        }
        else if (OperatingSystem.IsMacOS())
        {
            SetMacDefaults(onlyUnclaimed: false);
        }
        else if (OperatingSystem.IsLinux())
        {
            RegisterLinux(executable);
            SetLinuxDefaults(onlyUnclaimed: false);
        }
        else
        {
            throw new PlatformNotSupportedException("File associations are unavailable on this platform.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RegisterWindows(string executable)
    {
        string exeName = Path.GetFileName(executable);
        string command = $"\"{executable}\" \"%1\"";
        using RegistryKey user = Registry.CurrentUser;
        using RegistryKey classes = user.CreateSubKey(@"Software\Classes");
        using RegistryKey application = classes.CreateSubKey($@"Applications\{exeName}");
        application.SetValue("FriendlyAppName", ApplicationName);
        using (RegistryKey open = application.CreateSubKey(@"shell\open\command"))
            open.SetValue("", command);
        using RegistryKey supportedTypes = application.CreateSubKey("SupportedTypes");
        using RegistryKey capabilities = user.CreateSubKey(WindowsCapabilities);
        capabilities.SetValue("ApplicationName", ApplicationName);
        capabilities.SetValue("ApplicationDescription", "Open and edit CRI audio banks.");
        using RegistryKey associations = capabilities.CreateSubKey("FileAssociations");
        using RegistryKey mergedClasses = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Default);
        foreach (string extension in Extensions)
        {
            string progId = "LilacAudioTool" + extension.ToUpperInvariant();
            using RegistryKey type = classes.CreateSubKey(progId);
            type.SetValue("", $"CRI {extension[1..].ToUpperInvariant()} audio bank");
            using (RegistryKey open = type.CreateSubKey(@"shell\open\command"))
                open.SetValue("", command);
            using (RegistryKey openWith = classes.CreateSubKey($@"{extension}\OpenWithProgids"))
                openWith.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);

            // The extension fallback is subordinate to an explicit Windows default.
            using RegistryKey? existing = mergedClasses.OpenSubKey(extension);
            if (string.IsNullOrEmpty(existing?.GetValue("") as string))
            {
                using RegistryKey fallback = classes.CreateSubKey(extension);
                fallback.SetValue("", progId);
            }
            supportedTypes.SetValue(extension, "");
            associations.SetValue(extension, progId);
        }

        using RegistryKey applications = user.CreateSubKey(@"Software\RegisteredApplications");
        applications.SetValue(ApplicationName, WindowsCapabilities);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void RegisterLinux(string executable)
    {
        string? configuredDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        string dataHome = Path.IsPathFullyQualified(configuredDataHome ?? "")
            ? configuredDataHome!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        const string mimeFile = "the-realbobi-lilac-audio-tool.xml";
        string mimePackage = Path.Combine(dataHome, "mime", "packages", mimeFile);
        const string mimeXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
              <mime-type type="application/x-cri-acb">
                <comment>CRI ACB audio bank</comment>
                <glob pattern="*.acb"/>
              </mime-type>
              <mime-type type="application/x-cri-afs2">
                <comment>CRI AWB audio bank</comment>
                <glob pattern="*.awb"/>
                <magic priority="70"><match type="string" value="AFS2" offset="0"/></magic>
              </mime-type>
            </mime-info>
            """;
        if (!File.Exists(mimePackage) || File.ReadAllText(mimePackage) != mimeXml ||
            !File.Exists(Path.Combine(dataHome, "mime", "mime.cache")))
        {
            DirectoryInfo stage = Directory.CreateTempSubdirectory("lilac-mime-");
            try
            {
                string stagedMime = Path.Combine(stage.FullName, mimeFile);
                File.WriteAllText(stagedMime, mimeXml);
                RunXdgMime("install", "--mode", "user", stagedMime);
            }
            finally
            {
                stage.Delete(recursive: true);
            }
        }

        // Desktop Entry escaping is decoded once for the string value and again for Exec arguments.
        string exec = executable.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"")
            .Replace("$", "\\\\$").Replace("`", "\\\\`").Replace("%", "%%");
        string desktop = $"""
            [Desktop Entry]
            Type=Application
            Name={ApplicationName}
            Exec="{exec}" %f
            MimeType={AcbMime};{AwbMime};
            Categories=AudioVideo;Audio;
            Terminal=false
            """;
        string desktopPath = Path.Combine(Directory.CreateDirectory(Path.Combine(dataHome, "applications")).FullName, DesktopFile);
        if (!File.Exists(desktopPath) || File.ReadAllText(desktopPath) != desktop)
        {
            File.WriteAllText(desktopPath, desktop);
            try
            {
                RunDesktopTool("update-desktop-database", Path.GetDirectoryName(desktopPath)!);
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
            {
                // Some desktops discover user entries directly and do not install this optional cache tool.
            }
        }
    }

    private static void SetLinuxDefaults(bool onlyUnclaimed)
    {
        ApplyDefaults(extension =>
        {
            string type = extension == ".acb" ? AcbMime : AwbMime;
            string current = RunXdgMime("query", "default", type);
            if (current == DesktopFile || (onlyUnclaimed && current.Length > 0 && current != PreviousDesktopFile))
                return;

            RunXdgMime("default", DesktopFile, type);
            if (RunXdgMime("query", "default", type) != DesktopFile)
                throw new IOException($"The desktop did not select Lilac as the default application for {type}.");
        });
    }

    private static string RunXdgMime(params string[] args) => RunDesktopTool("xdg-mime", args);

    private static string RunDesktopTool(string name, params string[] args)
    {
        var startInfo = new ProcessStartInfo(name, args) { RedirectStandardOutput = true, RedirectStandardError = true };
        using Process process = Process.Start(startInfo) ?? throw new IOException($"Could not start {name}.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20_000))
        {
            process.Kill(entireProcessTree: true);
            throw new IOException($"{name} timed out.");
        }
        if (process.ExitCode != 0)
            throw new IOException($"{name} exited with code {process.ExitCode}: {stderr.GetAwaiter().GetResult().Trim()}");
        return stdout.GetAwaiter().GetResult().Trim();
    }

    private static void SetMacDefaults(bool onlyUnclaimed)
    {
        IntPtr bundleId = CFBundleGetIdentifier(CFBundleGetMainBundle());
        if (bundleId == IntPtr.Zero)
            throw new IOException("Could not identify the Lilac macOS application bundle.");

        ApplyDefaults(extension =>
        {
            IntPtr typeId = CopyMacBankType(extension);
            if (typeId == IntPtr.Zero)
                throw new IOException($"Could not create the macOS type identifier for {extension}.");

            try
            {
                IntPtr current = LSCopyDefaultRoleHandlerForContentType(typeId, AllRoles);
                if (current != IntPtr.Zero)
                {
                    IntPtr previousBundle = CFStringCreateWithCString(IntPtr.Zero, PreviousBundleIdentifier, Utf8);
                    bool keepCurrent = CFEqual(current, bundleId) ||
                        (onlyUnclaimed && (previousBundle == IntPtr.Zero || !CFEqual(current, previousBundle)));
                    if (previousBundle != IntPtr.Zero)
                        CFRelease(previousBundle);
                    CFRelease(current);
                    if (keepCurrent)
                        return;
                }

                int status = LSSetDefaultRoleHandlerForContentType(typeId, AllRoles, bundleId);
                if (status != 0)
                    throw new IOException($"Launch Services could not set the {extension} default (OSStatus {status}).");
                IntPtr selected = LSCopyDefaultRoleHandlerForContentType(typeId, AllRoles);
                try
                {
                    if (selected == IntPtr.Zero || !CFEqual(selected, bundleId))
                        throw new IOException($"Launch Services did not select Lilac for {extension}.");
                }
                finally
                {
                    if (selected != IntPtr.Zero)
                        CFRelease(selected);
                }
            }
            finally
            {
                CFRelease(typeId);
            }
        });
    }

    private static IntPtr CopyMacBankType(string extension)
    {
        IntPtr tagKind = CFStringCreateWithCString(IntPtr.Zero, "public.filename-extension", Utf8);
        IntPtr tag = CFStringCreateWithCString(IntPtr.Zero, extension[1..], Utf8);
        IntPtr previousType = CFStringCreateWithCString(IntPtr.Zero, PreviousBundleIdentifier + extension, Utf8);
        try
        {
            // Launch Services can still prefer the previous UTI after an upgrade.
            if (tagKind != IntPtr.Zero && tag != IntPtr.Zero && previousType != IntPtr.Zero)
            {
                IntPtr preferred = UTTypeCreatePreferredIdentifierForTag(tagKind, tag, IntPtr.Zero);
                if (preferred != IntPtr.Zero)
                {
                    if (CFEqual(preferred, previousType))
                        return preferred;
                    CFRelease(preferred);
                }
            }

            return CFStringCreateWithCString(IntPtr.Zero, BundleIdentifier + extension, Utf8);
        }
        finally
        {
            if (tagKind != IntPtr.Zero)
                CFRelease(tagKind);
            if (tag != IntPtr.Zero)
                CFRelease(tag);
            if (previousType != IntPtr.Zero)
                CFRelease(previousType);
        }
    }

    private static void ApplyDefaults(Action<string> apply)
    {
        var failures = new List<string>();
        var exceptions = new List<Exception>();
        foreach (string extension in Extensions)
        {
            try
            {
                apply(extension);
            }
            catch (Exception exception) when (exception is IOException or Win32Exception)
            {
                failures.Add(extension);
                exceptions.Add(exception);
            }
        }
        if (failures.Count > 0)
            throw new DefaultAssociationException(failures, new AggregateException(exceptions));
    }

    internal sealed class DefaultAssociationException(IReadOnlyList<string> failedExtensions, Exception innerException)
        : IOException(innerException.Message, innerException)
    {
        internal IReadOnlyList<string> FailedExtensions { get; } = failedExtensions;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFBundleGetMainBundle();

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFBundleGetIdentifier(IntPtr bundle);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFEqual(IntPtr left, IntPtr right);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);

    [DllImport(CoreServices)]
    private static extern IntPtr UTTypeCreatePreferredIdentifierForTag(IntPtr tagKind, IntPtr tag, IntPtr conformsTo);

    [DllImport(CoreServices)]
    private static extern int LSSetDefaultRoleHandlerForContentType(IntPtr typeId, uint roles, IntPtr handlerBundleId);

    [DllImport(CoreServices)]
    private static extern IntPtr LSCopyDefaultRoleHandlerForContentType(IntPtr typeId, uint roles);
}
