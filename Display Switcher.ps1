# Display Switcher: tray app for zoom and resolution. Compiles the .cs files beside it, then runs them.
$ErrorActionPreference = 'Stop'
try {
    # Windows Terminal keeps its window on the taskbar until the program it launched ends.
    # So start the real app as a separate process with no window, and let this one exit.
    if ($args -notcontains '--child') {
        $si = New-Object Diagnostics.ProcessStartInfo "$PSHOME\powershell.exe"
        $si.Arguments = "-NoProfile -ExecutionPolicy RemoteSigned -File `"$PSCommandPath`" --child $args"
        $si.UseShellExecute = $false
        $si.CreateNoWindow = $true
        [void][Diagnostics.Process]::Start($si)
        exit 0
    }

    # Must come before any window or WPF type is used: lets the panel rescale per monitor.
    Add-Type -Namespace DisplaySwitcher -Name Dpi -MemberDefinition @'
[DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
[DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
'@
    if (-not [DisplaySwitcher.Dpi]::SetProcessDpiAwarenessContext([IntPtr](-4))) {
        [void][DisplaySwitcher.Dpi]::SetThreadDpiAwarenessContext([IntPtr](-4))
    }
    [AppContext]::SetSwitch('Switch.System.Windows.DoNotScaleForDpiChanges', $false)

    $refs = 'PresentationFramework','PresentationCore','WindowsBase','System.Xaml','UIAutomationTypes','System.Windows.Forms','System.Drawing' |
        ForEach-Object { (Add-Type -AssemblyName $_ -PassThru | Select-Object -First 1).Assembly.Location }
    Add-Type -Path "$PSScriptRoot\App.cs","$PSScriptRoot\Displays.cs","$PSScriptRoot\Choices.cs" -ReferencedAssemblies (@($refs) + 'System.Core')
    [DisplaySwitcher.Program]::Folder = $PSScriptRoot
    [DisplaySwitcher.Program]::Main([string[]]$args)
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show("Display Switcher could not start.`n`n$_", 'Display Switcher')
    exit 1
}
