// Also compiled into ZeroBuilder.Setup (net472) via a linked <Compile>.
namespace ZeroBuilder.Infrastructure.Servicing;

internal static class SafeShortcutScript
{
    // A .lnk may be an NTFS hard link into WinSxS, so never save in place: edit a sibling copy, delete the name, move the copy in.
    internal const string Function = """
        function Set-PZShortcutIcon($wsh, $lnk, $icon) {
            $tmp = Join-Path (Split-Path -Parent $lnk) ('~pz' + [guid]::NewGuid().ToString('N') + '.lnk')
            try {
                Copy-Item -LiteralPath $lnk -Destination $tmp -ErrorAction Stop
                $sc = $wsh.CreateShortcut($tmp)
                $sc.IconLocation = $icon
                $sc.Save()
                Remove-Item -LiteralPath $lnk -Force -ErrorAction Stop
                Move-Item -LiteralPath $tmp -Destination $lnk -ErrorAction Stop
            } catch {
                if (-not (Test-Path -LiteralPath $lnk) -and (Test-Path -LiteralPath $tmp)) { Copy-Item -LiteralPath $tmp -Destination $lnk }
            } finally {
                if ((Test-Path -LiteralPath $lnk) -and (Test-Path -LiteralPath $tmp)) { Remove-Item -LiteralPath $tmp -Force }
            }
        }
        """;
}
