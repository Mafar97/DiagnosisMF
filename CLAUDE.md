# Regras deste repositório

## Publicar versão

Todo merge ou push na `main` com uma `<Version>` ainda não publicada (em
`src/DiagnosticoWin.App/DiagnosticoWin.App.csproj`) vira release sozinho, por
`.github/workflows/release.yml`, e chega aos PCs pelo botão "Atualizações".

Por isso, o Claude só faz um merge ou push na `main` que gere uma versão depois que o dono do
repositório autorizar **aquela versão** na conversa. A autorização de uma versão não vale para a
próxima. Sem ela, deixe o pull request aberto e pergunte.
