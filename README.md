# Diagnosis MF

Substituto amigável do Visualizador de Eventos: lê os logs do Windows e os arquivos de tela azul
(minidumps) e explica em português o que aconteceu, quem provavelmente causou e como resolver.

## Como usar

1. Coloque a pasta onde quiser e rode `DiagnosisMF.exe` uma vez: ele cria sozinho os atalhos **Diagnosis MF** no Menu Iniciar e na Área de Trabalho (e os mantém certos se você mudar a pasta). Precisa do .NET 10 Desktop Runtime.
2. Clique em **Reabrir como administrador** na faixa amarela. Sem isso o app não consegue abrir
   `C:\Windows\Minidump`, que é de onde sai o nome do driver culpado nas telas azuis.
3. Escolha o período (24 h, 7, 30 ou 90 dias). Cada problema mostra:
   - título em linguagem simples, quando aconteceu ("há 5 minutos") e quantas vezes repetiu;
   - o componente suspeito (driver, DLL, programa) e a confiança;
   - passos de **Como resolver**, do mais provável ao menos provável;
   - **Detalhes técnicos** (código, parâmetros, arquivo de dump, mensagem original) para copiar.
4. **Monitorar em tempo real** deixa um ícone na bandeja e avisa assim que algo novo acontece.
   **Iniciar com o Windows** abre o app escondido na bandeja e avisa sobre telas azuis que
   aconteceram antes do reinício.
5. **Exportar relatório** salva um `.md` para mandar a alguém ou colar num fórum.

Linha de comando: `diagnosismf-cli.exe 30` (relatório dos últimos 30 dias) ou
`diagnosismf-cli.exe --dump C:\Windows\Minidump\arquivo.dmp`.

## Aba Desempenho

Mostra ao vivo o uso de CPU, RAM, GPU, memória de vídeo, disco e rede (os mesmos contadores do
Gerenciador de Tarefas) e o programa que mais usa CPU e RAM. A cada 5 segundos faz uma leitura e a
cada 5 minutos grava um resumo com **média e pico** de cada componente e o programa que mais usava
no momento do pico. Os registros ficam em `%LocalAppData%\DiagnosisMF\desempenho\AAAA-MM-DD.csv`
(um por dia, abre no Excel) e são apagados depois de 10 dias. A aba tem gráfico por componente,
tabela de picos do período (3 h, 24 h, 3 dias ou 10 dias) e a lista dos registros.
Só grava enquanto o app está aberto ou na bandeja: use "Iniciar com o Windows".

## Idiomas

O app vem em **português (Brasil)** por padrão e também fala **English, Español, 日本語, Tagalog e 简体中文**. Troque no seletor 🌐 do rodapé; o app reinicia já no idioma novo (a escolha fica salva). Diagnósticos, recomendações e o relatório exportado saem no idioma escolhido. Na linha de comando: `diagnosismf-cli 7 --idioma en`.

As traduções ficam em `src/DiagnosticoWin.Core/lang/*.json`, no formato `"texto em português": "tradução"`. Texto sem tradução aparece em português.

## MFHub

Se você usa a barra MFHub (0.3.0 ou mais nova), o app deixa em `%LocalAppData%\MFHub\apps\diagnosismf.json` os 3 últimos
problemas (título, tipo, gravidade, hora e repetições), sem os inofensivos. O arquivo é refeito a cada exame e a cada
problema detectado ao vivo. Sem o MFHub, nada muda no app.

## Atualização automática

O botão **⬆ Atualizações** (e uma verificação automática a cada 12 horas) consulta a release mais
recente deste repositório no GitHub. Se a versão for maior que a instalada, aparece uma faixa verde
**Atualizar agora**: o app baixa o zip, troca o `DiagnosisMF.exe` (e o `diagnosismf-cli.exe`) na
mesma pasta e reabre sozinho.

Para publicar uma versão nova:
1. Aumente `<Version>` em `src/DiagnosticoWin.App/DiagnosticoWin.App.csproj`.
2. Gere o zip com `DiagnosisMF.exe` e `diagnosismf-cli.exe` (comando de publish no fim deste README).
3. No GitHub: **Releases → Draft a new release**, tag `vX.Y.Z` (igual à `<Version>`), anexe o zip
   com "DiagnosisMF" no nome (ex.: `DiagnosisMF-v0.5.0.zip`) e publique.

## O que é analisado

| Fonte | O que vira |
|---|---|
| System: WER-SystemErrorReporting 1001 (BugCheck) + minidump | Tela azul com código traduzido e driver suspeito |
| System: Kernel-Power 41 / EventLog 6008 | Desligamento inesperado (falta de energia, congelamento, botão segurado) |
| Application: Application Error 1000 | Programa fechou sozinho, com a exceção e o módulo culpado (ex.: DLL da NVIDIA) |
| Application: Application Hang 1002, .NET Runtime 1026 | Programa congelou / erro .NET |
| System: Display 4101, nvlddmkm | Driver de vídeo reiniciado (tela piscou/ficou preta) |
| WHEA-Logger 1/17/18/19/47 | Erros de hardware (CPU, RAM, PCIe) |
| disk 7/11/51/153, Ntfs 55, stornvme/storahci 129 | Problemas de disco e SSD |
| Service Control Manager 7000/7009/7011/7023/7026/7031/7034 | Serviços e drivers que falharam |
| Kernel-PnP 219, Resource-Exhaustion 2004, Kernel-Processor-Power 37 | Driver não carregou, falta de memória, CPU limitada por temperatura |
| `C:\Windows\LiveKernelReports` | Travamentos recuperados (vídeo/USB) sem tela azul |

A leitura usa os *dados* dos eventos, não o texto da mensagem, então funciona com o Windows em
qualquer idioma (inclusive japonês).

## Como o driver culpado é encontrado

O leitor de minidump (`KernelDumpReader`) lê o cabeçalho `PAGEDU64` (código e parâmetros) e, nos
dumps de triagem, a lista de drivers carregados com endereços, o contexto da CPU e a pilha.
Em seguida procura, nesta ordem: parâmetros da tela azul que apontam para dentro de um driver,
endereço da exceção, instrução que falhou e endereços na pilha. Drivers de terceiros têm prioridade
sobre componentes do Windows (que costumam ser só a vítima). É uma versão simplificada do
`!analyze -v` do WinDbg: acerta a maioria dos casos comuns, mas casos de corrupção de memória
podem apontar o driver errado.

## Base de regras

`src/DiagnosticoWin.Core/Rules/knowledge.json` tem 41 códigos de tela azul, 19 códigos de exceção
e ~190 drivers/DLLs (vídeo, áudio, rede, Wi-Fi, armazenamento, antivírus, anti-cheat, RGB...).
Para acrescentar regras sem recompilar, crie `%AppData%\DiagnosticoWin\regras.json` com a mesma
estrutura; ele é somado à base (e tem prioridade).

## Estrutura

```
src/DiagnosticoWin.Core   leitura de logs, minidumps, base de regras e diagnóstico (testável fora do Windows)
src/DiagnosticoWin.App    interface WPF, bandeja e notificações
src/DiagnosticoWin.Cli    versão de linha de comando
tests/                    testes (minidump sintético, regras, deduplicação)
```

Compilar: `dotnet build` (SDK .NET 10). Gerar os .exe leves (precisam do .NET 10 Desktop Runtime):
`dotnet publish src/DiagnosticoWin.App -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -o out`
`dotnet publish src/DiagnosticoWin.Cli -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -o out`
