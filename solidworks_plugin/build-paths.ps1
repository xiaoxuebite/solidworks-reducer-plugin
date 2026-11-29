function Read-PluginPath([string]$PointerFile) {
    $path = [IO.File]::ReadAllText($PointerFile).Trim()
    if (![IO.Path]::IsPathRooted($path)) {
        $path = Join-Path (Split-Path -Parent $PointerFile) $path
    }
    return [IO.Path]::GetFullPath($path)
}

function Invoke-PluginPython {
    if ($env:REDUCER_SW_PYTHON) {
        $python = [Environment]::ExpandEnvironmentVariables($env:REDUCER_SW_PYTHON.Trim().Trim('"'))
        & $python @args
    } else {
        & py.exe -3.12 @args
    }
}
