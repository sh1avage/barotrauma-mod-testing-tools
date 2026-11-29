<#
Build the Mod Testing Tools plugin (client and server parts) without the .NET SDK, and optionally install it.

  pwsh -File tools/build.ps1            compile both sides in memory, report errors (nothing is written)
  pwsh -File tools/build.ps1 -Deploy    compile, write both DLLs and install the mod into <game>/LocalMods/ModTestingTools
  pwsh -File tools/build.ps1 -OutDirectory <dir>   compile and write both DLLs to <dir>\<side>\ (nothing installed)

Two assemblies: CSharp/Shared + CSharp/Client -> ModTestingToolsClient.dll (Barotrauma.exe, symbol CLIENT) and
CSharp/Shared + CSharp/Server -> ModTestingToolsServer.dll (DedicatedServer.exe, also when a player hosts; SERVER).

How it works (same approach as the SeamlessArrival project's tools/build-plugin.ps1):
 - Barotrauma 1.15+ loads plugin DLLs itself (filelist.xml -> PluginInfo.xml -> MainAssemblyInfo).
 - The game's assemblies are "publicized" first (every type and member made public) with the Mono.Cecil that ships
   with the game, into %TEMP%\barotrauma-publicized\<hash of the game file>\ (never into this folder). At run time
   CSharp/Shared/PluginAccess.cs (IgnoresAccessChecksTo) allows that access.
 - Compiled with the Roslyn bundled with PowerShell 7 (pwsh), against the game folder's own .NET 8 libraries.
 - The metadata the game requires (name, version, AssemblyCompany, GameVersion) is generated here.
 - Deterministic and reproducible: the same sources give the same DLL on any computer (with the same PowerShell 7
   and game versions), so the game does not ask again to approve unchanged code, and anyone can rebuild the
   published DLL from the sources and compare SHA-256.

Exit codes: 0 ok, 1 compile errors (printed with file and line), 2 the build or install could not run.
#>
param(
    [switch]$Deploy,
    [string]$OutDirectory,
    [string]$GameDirectory = $(if ($env:BAROTRAUMA_DIR) { $env:BAROTRAUMA_DIR } else { 'C:\Program Files (x86)\Steam\steamapps\common\Barotrauma' })
)
$ErrorActionPreference = 'Stop'
trap {
    Write-Output "cannot build: $_"
    exit 2
}

$projectDirectory = Split-Path -Parent $PSScriptRoot
$packageDirectory = Join-Path $projectDirectory 'ModTestingTools'
$installName = 'ModTestingTools'

$roslyn = Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll'
if ($PSVersionTable.PSEdition -ne 'Core' -or -not (Test-Path -LiteralPath $roslyn)) {
    Write-Output "cannot build: needs PowerShell 7 (pwsh) with its bundled Roslyn; this is PowerShell $($PSVersionTable.PSVersion) at $PSHOME"
    exit 2
}
$cecil = Join-Path $GameDirectory 'Mono.Cecil.dll'
if (-not (Test-Path -LiteralPath (Join-Path $GameDirectory 'Barotrauma.dll')) -or -not (Test-Path -LiteralPath $cecil)) {
    Write-Output "cannot build: no Barotrauma installation with Mono.Cecil.dll at $GameDirectory (set BAROTRAUMA_DIR)"
    exit 2
}

Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll')
Add-Type -Path $roslyn
Add-Type -Path $cecil
if (-not ('ModTestingToolsPublicizer' -as [type])) {
Add-Type -ReferencedAssemblies $cecil, 'netstandard', 'System.Linq', 'System.Collections', 'System.Runtime' -TypeDefinition @'
using System.Linq;
using Mono.Cecil;

public static class ModTestingToolsPublicizer
{
    /// <summary>Make every type, method and field public (explicit interface implementations and event backing
    /// fields excepted: publicizing those would clash with the members they implement or back).</summary>
    public static void Publicize(string source, string target, string searchDirectory)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(searchDirectory);
        using (var assembly = AssemblyDefinition.ReadAssembly(source, new ReaderParameters { AssemblyResolver = resolver }))
        {
            foreach (TypeDefinition type in assembly.MainModule.GetTypes())
            {
                if (type.IsNested) { type.IsNestedPublic = true; } else { type.IsPublic = true; }
                foreach (MethodDefinition method in type.Methods)
                {
                    if (method.HasOverrides && method.IsPrivate) { continue; }
                    method.IsPublic = true;
                }
                var eventNames = type.Events.Select(e => e.Name).ToHashSet();
                foreach (FieldDefinition field in type.Fields)
                {
                    if (eventNames.Contains(field.Name) || field.Name.StartsWith("<")) { continue; }
                    field.IsPublic = true;
                }
            }
            assembly.Write(target);
        }
    }
}
'@
}

function Get-PublicizedPath([string]$fileName) {
    $original = Join-Path $GameDirectory $fileName
    $hash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash.Substring(0, 16)
    $directory = Join-Path ([System.IO.Path]::GetTempPath()) "barotrauma-publicized\$hash"
    $target = Join-Path $directory $fileName
    if (-not (Test-Path -LiteralPath $target)) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
        $partial = "$target.partial$PID"
        [ModTestingToolsPublicizer]::Publicize($original, $partial, $GameDirectory)
        Move-Item -LiteralPath $partial -Destination $target -Force
        Write-Host "publicized $fileName -> $target"
    }
    return $target
}


$filelist = Get-Content -Raw -LiteralPath (Join-Path $packageDirectory 'filelist.xml')
$modVersion = if ($filelist -match 'modversion="([0-9.]+)"') { $Matches[1] } else { '0.0.0' }
$assemblyVersion = (($modVersion.Split('.') + @('0', '0', '0', '0'))[0..3]) -join '.'
$gameVersion = (Get-Item -LiteralPath (Join-Path $GameDirectory 'Barotrauma.dll')).VersionInfo.FileVersion

# The game is a self-contained .NET 8 application: its folder holds the runtime libraries (System.*, ...) and the
# third-party ones it uses (MonoGame, Farseer, ...). Native DLLs are skipped.
$libraryReferences = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach ($file in Get-ChildItem -LiteralPath $GameDirectory -Filter '*.dll') {
    if ($file.Name -match '^(Barotrauma|BarotraumaCore|DedicatedServer|Basic\.Reference\.Assemblies.*)\.dll$') { continue }
    try { $null = [System.Reflection.AssemblyName]::GetAssemblyName($file.FullName) } catch { continue }
    $libraryReferences.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
}

# Returns the DLL bytes, or $null when the side doesn't compile (errors are printed).
function Build-Side([string]$side) {
    $assemblyName = "ModTestingTools$side"
    $gameAssembly = if ($side -eq 'Client') { 'Barotrauma.dll' } else { 'DedicatedServer.dll' }
    $references = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new($libraryReferences)
    foreach ($fileName in @($gameAssembly, 'BarotraumaCore.dll')) {
        $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Get-PublicizedPath $fileName)))
    }
    $assemblyInfo = @"
[assembly: System.Reflection.AssemblyTitle("$assemblyName")]
[assembly: System.Reflection.AssemblyProduct("Mod Testing Tools")]
[assembly: System.Reflection.AssemblyCompany("Mod Testing Tools")]
[assembly: System.Reflection.AssemblyVersion("$assemblyVersion")]
[assembly: System.Reflection.AssemblyInformationalVersion("$modVersion")]
[assembly: System.Reflection.AssemblyMetadata("GameVersion", "$gameVersion")]
"@
    $parseOptions = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.
        WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp12).
        WithPreprocessorSymbols([string[]]@($side.ToUpperInvariant()))
    $trees = [System.Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
    # The here-string above takes the line endings of this script file, which Git may check out as CRLF.
    $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($assemblyInfo.Replace("`r`n", "`n"), $parseOptions, 'AssemblyInfo.generated.cs', [System.Text.Encoding]::UTF8))
    # Reproducible on any computer: the DLL (with its embedded PDB) must not depend on where the project lies, so
    # the sources are named by their path inside the project ("ModTestingTools/CSharp/Shared/Loc.cs"; a full path
    # would also put the author's user name into the published DLL). Files are taken in ordinal order (culture
    # sorting differs between systems) and with LF line endings (Git may check them out as CRLF).
    foreach ($part in @('Shared', $side)) {
        $sources = @(Get-ChildItem -LiteralPath (Join-Path $packageDirectory "CSharp\$part") -Filter '*.cs')
        [System.Array]::Sort([string[]]@($sources.Name), $sources, [System.StringComparer]::Ordinal)
        foreach ($source in $sources) {
            $text = [System.IO.File]::ReadAllText($source.FullName).Replace("`r`n", "`n")
            $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(
                $text, $parseOptions, "ModTestingTools/CSharp/$part/$($source.Name)", [System.Text.Encoding]::UTF8))
        }
    }
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary).
        WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).
        WithDeterministic($true)
    $fullCompilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($assemblyName, $trees, $references, $options)
    $errors = @($fullCompilation.GetDiagnostics() | Where-Object { $_.Severity -eq [Microsoft.CodeAnalysis.DiagnosticSeverity]::Error })
    if ($errors.Count -gt 0) {
        $errors | ForEach-Object { Write-Host $_.ToString() }
        Write-Host "$side compilation: False; source files: $($trees.Count - 1); mod $modVersion; game $gameVersion"
        return $null
    }
    # The embedded PDB records every reference given to the compiler (file name, size, time stamp, MVID). The game
    # folder may hold extra DLLs (e.g. left over from LuaCs: MoonSharp, Sigil, LightInject...), and other people's
    # folders don't, so the DLL is compiled again with only the references the code uses, in ordinal order of file
    # name: then it depends only on the game's own files.
    $used = @($fullCompilation.GetUsedAssemblyReferences())
    [System.Array]::Sort([string[]]@($used | ForEach-Object { [System.IO.Path]::GetFileName($_.Display) }), $used, [System.StringComparer]::Ordinal)
    $usedReferences = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    foreach ($reference in $used) { $usedReferences.Add($reference) }
    $compilation = $fullCompilation.WithReferences($usedReferences)
    Write-Host "$side compiled against the $($usedReferences.Count) of $($references.Count) assemblies it uses"
    # The PDB is embedded, so errors from the plugin carry file names and line numbers.
    $emitOptions = [Microsoft.CodeAnalysis.Emit.EmitOptions]::new().WithDebugInformationFormat([Microsoft.CodeAnalysis.Emit.DebugInformationFormat]::Embedded)
    $stream = [System.IO.MemoryStream]::new()
    try {
        $result = $compilation.Emit($stream, $null, $null, $null, $null, $emitOptions)
        $result.Diagnostics | Where-Object { $_.Severity -eq [Microsoft.CodeAnalysis.DiagnosticSeverity]::Error } | ForEach-Object { Write-Host $_.ToString() }
        # CS0436: our IgnoresAccessChecksTo attribute also exists publicly in MonoMod.Utils; harmless (ours is used).
        # CS1701: DedicatedServer refers to System.Collections.Immutable 8.0, the game ships 9.0; .NET unifies them.
        $warningList = @($result.Diagnostics | Where-Object { $_.Severity -eq [Microsoft.CodeAnalysis.DiagnosticSeverity]::Warning -and $_.Id -notin @('CS0436', 'CS1701') })
        $warningList | ForEach-Object { Write-Host "warning: $($_.ToString())" }
        Write-Host "$side compilation: $($result.Success); source files: $($trees.Count - 1); warnings: $($warningList.Count); mod $modVersion; game $gameVersion"
        if (-not $result.Success) { return $null }
        # One DLL per side runs on Windows, Linux and macOS only if it references platform-neutral assemblies.
        # The platform builds of the game differ in e.g. MonoGame.Framework.Windows/Linux/MacOS.NetStandard, SharpDX,
        # Facepunch.Steamworks.Win64: referencing any of them would tie the plugin to one platform.
        $bytes = $stream.ToArray()
        $definition = [Mono.Cecil.AssemblyDefinition]::ReadAssembly([System.IO.MemoryStream]::new($bytes))
        try {
            $references = @($definition.MainModule.AssemblyReferences | ForEach-Object Name)
            $allowed = '^(System(\..+)?|netstandard|mscorlib|Microsoft\.CSharp|Barotrauma|BarotraumaCore|DedicatedServer|XNATypes|Farseer\.NetStandard)$'
            $platformSpecific = @($references | Where-Object { $_ -notmatch $allowed })
            Write-Host "$side references: $($references -join ', ')"
            if ($platformSpecific.Count -gt 0) {
                Write-Host "$side refers to platform-specific assemblies: $($platformSpecific -join ', ') - it would not load on every platform"
                return $null
            }
        }
        finally { $definition.Dispose() }
        return , $bytes
    }
    finally { $stream.Dispose() }
}

$built = @{}
foreach ($side in @('Client', 'Server')) {
    $bytes = Build-Side $side
    if ($null -eq $bytes) { exit 1 }
    $built[$side] = $bytes
}
if ($OutDirectory) {
    foreach ($side in @('Client', 'Server')) {
        $dll = Join-Path (New-Item -ItemType Directory -Force -Path (Join-Path $OutDirectory $side)).FullName "ModTestingTools$side.dll"
        [System.IO.File]::WriteAllBytes($dll, $built[$side])
        Write-Output "wrote $dll ($($built[$side].Length) bytes)"
    }
}
if (-not $Deploy) { exit 0 }

$running = @(Get-Process -Name 'Barotrauma', 'DedicatedServer' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Output "cannot install: the game or its server is running (PID $($running.Id -join ', ')); a loaded plugin DLL is locked. Close it first."
    exit 2
}
$installDirectory = Join-Path $GameDirectory "LocalMods\$installName"
New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
foreach ($name in @('filelist.xml', 'PluginInfo.xml')) {
    # Written with LF line endings, as stored in Git, so the installed (and uploaded) files are byte for byte the same
    # however Git checked the sources out. A UTF-8 BOM, if any, is kept.
    $text = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes((Join-Path $packageDirectory $name)))
    [System.IO.File]::WriteAllBytes((Join-Path $installDirectory $name), [System.Text.Encoding]::UTF8.GetBytes($text.Replace("`r`n", "`n")))
}
# Up to v1.4.1 the DLLs lived in bin\Windows\<side>; they are platform-neutral now (bin\<side>).
$oldBin = Join-Path $installDirectory 'bin\Windows'
if (Test-Path -LiteralPath $oldBin) { Remove-Item -LiteralPath $oldBin -Recurse -Force; Write-Output "removed the old $oldBin" }
foreach ($side in @('Client', 'Server')) {
    $binDirectory = Join-Path $installDirectory "bin\$side"
    New-Item -ItemType Directory -Force -Path $binDirectory | Out-Null
    $dll = Join-Path $binDirectory "ModTestingTools$side.dll"
    [System.IO.File]::WriteAllBytes($dll, $built[$side])
    $md5 = (Get-FileHash -LiteralPath $dll -Algorithm MD5).Hash
    Write-Output "installed $dll ($($built[$side].Length) bytes, MD5 $md5)"
}
exit 0
