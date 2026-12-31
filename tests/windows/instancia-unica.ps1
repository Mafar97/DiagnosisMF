# Abre o app várias vezes seguidas e confere que sobra uma cópia só: a última aberta.
param([Parameter(Mandatory)][string]$Exe, [string]$ExeAntigo)
$ErrorActionPreference = 'Stop'
$falhas = 0

function Copias { @(Get-Process DiagnosisMF -ErrorAction SilentlyContinue) }

function Conferir([string]$caso, [int]$esperado) {
    # Espera estabilizar: a contagem certa precisa se manter por 5 segundos.
    $fim = (Get-Date).AddSeconds(45); $desde = $null
    while ((Get-Date) -lt $fim) {
        $c = Copias
        if ($c.Count -eq 1 -and ($esperado -eq 0 -or $c[0].Id -eq $esperado)) {
            if (-not $desde) { $desde = Get-Date }
            if (((Get-Date) - $desde).TotalSeconds -ge 5) { Write-Host "OK     $caso"; return }
        } else { $desde = $null }
        Start-Sleep -Milliseconds 250
    }
    Write-Host "FALHOU $caso (cópias: $((Copias).Id -join ', '); esperada: $esperado)"
    $script:falhas++
}

function Abrir([string]$exe, [string[]]$opcoes) {
    if ($opcoes) { (Start-Process $exe -ArgumentList $opcoes -PassThru).Id } else { (Start-Process $exe -PassThru).Id }
}

function Limpar { Copias | Stop-Process -Force; Start-Sleep 1 }

Limpar
$id = Abrir $Exe; Conferir 'abrir uma vez' $id
$id = Abrir $Exe; Conferir 'abrir de novo: a nova fica e a antiga fecha' $id
foreach ($i in 1..6) { $id = Abrir $Exe }
Conferir 'abrir 6 vezes seguidas: fica a última' $id
$null = Abrir $Exe '--bandeja'; Conferir 'início automático não fecha a que já está aberta' $id
Limpar
if ($ExeAntigo) {
    foreach ($i in 1..4) { $null = Abrir $ExeAntigo; Start-Sleep -Milliseconds 300 }
    Start-Sleep 15
    Write-Host "Cópias da versão antiga abertas: $((Copias).Count)"
    $id = Abrir $Exe; Conferir 'a versão nova fecha as cópias da antiga' $id
    Limpar
}
exit $falhas
