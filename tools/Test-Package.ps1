param(
    [string]$PackagePath = 'artifacts/module.zip'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
try {
    $marker = $package.GetEntry('##Dll')
    if (-not $marker) {
        throw 'Module ZIP must contain ##Dll at its root.'
    }

    $reader = [IO.StreamReader]::new($marker.Open())
    try {
        $assemblies = @($reader.ReadToEnd() -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    finally {
        $reader.Dispose()
    }

    if ($assemblies.Count -ne 1 -or $assemblies[0] -notmatch '^[^/\\]+\.dll$' -or -not $package.GetEntry($assemblies[0])) {
        throw '##Dll must name exactly one existing module DLL at the root of the ZIP.'
    }

    if ($assemblies[0] -ne 'Zapqio.Runner.Module.Printing.dll') {
        throw 'Unexpected printing module assembly.'
    }

    foreach ($file in @('Printing.Worker.exe', 'Printing.Worker.dll', 'Printing.Worker.runtimeconfig.json',
            'Printing.Worker.deps.json', 'pdfium.dll', 'Microsoft.Data.Sqlite.dll', 'e_sqlite3.dll',
            'SQLitePCLRaw.core.dll', 'SQLitePCLRaw.batteries_v2.dll', 'SQLitePCLRaw.provider.e_sqlite3.dll',
            'licenses/NOTICE.txt', 'licenses/Apache-2.0.txt', 'licenses/pdfium/LICENSE', 'licenses/pdfium/pdfium.txt')) {
        $dependency = $package.GetEntry("worker/$file")
        if (-not $dependency -or $dependency.Length -eq 0) {
            throw "Missing worker dependency: $file"
        }
    }

    foreach ($entry in $package.Entries) {
        if ($entry.Name -match '\.(pdf|db|db-wal|db-shm)$|^printing\.json$') {
            throw "Runtime data in the module ZIP: $($entry.FullName)"
        }

        if ($entry.Name -match '^(Zapqio\.Runner\.Module\.Core|LocalRunner|.*\.Tests|testhost|xunit.*)\.dll$') {
            throw "A host or test assembly was included in the module ZIP: $($entry.FullName)"
        }

        if ($entry.FullName -match '^(tests|tools|examples)/' -or $entry.FullName -match '\.(cs|csproj)$') {
            throw "Development files were included in the module ZIP: $($entry.FullName)"
        }
    }

    Write-Host "PASS module ZIP with $($assemblies[0]), worker, native dependencies and notices."
}
finally {
    $package.Dispose()
}
