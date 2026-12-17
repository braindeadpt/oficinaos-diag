# Baselines visuais do UiShots

Um PNG por captura do harness (`tools/UiShots`), com o mesmo nome do ficheiro
que o run grava em `out-store/ui-shots` (`main-claro.png`, `combo-escuro-aberto.png`, …).

No CI, o harness corre com `--baselines tools/UiShots/baselines` e reprova uma
captura quando mais de 0,5% dos pixéis se afastam do baseline (canais com
diferença > 16, para o anti-aliasing não contar). A diferença fica em
`diff-<nome>.png` no artefacto do run, com os pixéis diferentes a vermelho.

## Atualizar os baselines

Os baselines só se atualizam a partir do artefacto `ui-shots` do runner Windows
do CI. Não uses capturas locais nem `tools/atualizar-baselines-ui.ps1` como
fonte: Windows 11 e Windows Server 2022 escolhem fontes/métricas diferentes e o
baseline volta a falhar no CI.

Quando uma mudança de UI é intencional:

1. abre a PR e deixa o job Windows correr;
2. se a falha for na comparação, descarrega o artefacto `ui-shots` desse run da PR;
   se forem capturas novas e o CI ficar verde, não há artefacto automático —
   corre `gh workflow run ci.yml --ref <branch>` e usa o artefacto dessa
   execução manual do mesmo commit;
3. copia os PNGs para esta pasta, ignorando `diff-*`;
4. apaga baselines órfãos e acrescenta os baselines das capturas novas;
5. abre visualmente cada captura nova antes de a aceitar — sem baseline prévio,
   só essa revisão impede um ecrã partido de virar referência;
6. revê o diff das imagens no PR como se revê código.
