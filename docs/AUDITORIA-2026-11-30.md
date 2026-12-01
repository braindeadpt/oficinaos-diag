# Auditoria de segurança — oficinaos-diag (2026-11-30)

**Âmbito:** aplicação desktop Windows em C#/.NET — ferramenta de diagnóstico
auto de bancada. Trabalho só de leitura, sobre `main` @ `7f6fb77`.
**Método:** leitura integral dos ficheiros de risco e varrimento dirigido de
todos os 86 ficheiros `.cs` de produção (ledger no fim), mais
`tools/sign-release.ps1` e o fluxo de release. Ameaça principal conforme o
`SECURITY_MODEL.md` do ecossistema: internet (cadeia de update, endpoints);
a LAN da loja é risco aceite pelo dono.

## Tabela de achados

| # | Severidade | Título |
|---|-----------|--------|
| 1 | baixa | TOCTOU/injeção local no pacote e no script de update em `%TEMP%` previsível |
| 2 | baixa | `powershell.exe` do updater resolvido via PATH |
| 3 | baixa | PII de clientes em claro no disco local (outbox, histórico, log) |
| 4 | baixa | Resíduos de PII em `%TEMP%` se a app morrer a meio de uma recolha |
| 5 | baixa | `http://` não-loopback aceite para a Cloud com mero aviso |
| 6 | nota | Binários sem assinatura Authenticode (endurecimento) |

**Sem achados críticos, altos ou médios.** O código está consistentemente
endurecido — na maioria das frentes prioritárias do brief a resposta
encontrada foi "já está tratado, e bem" (ver secção "Verificado correto").

---

## Detalhe dos achados

### 1. TOCTOU/injeção local no pacote e no script de update — baixa

**Evidência:** `src/OficinaDiag.Core/Cloud/UpdateChecker.cs:207-247`.
O zip é descarregado para `%TEMP%\oficinaos-diag-{tag}.zip` e o script
staged para `%TEMP%\oficinaos-diag-update-{tag}.ps1` — ambos com nomes
previsíveis. O SHA256 do zip é verificado contra o SHA256SUMS assinado
**no momento do download**, mas a extração acontece mais tarde — no script
PowerShell staged, que corre depois de a app sair. Entre a verificação e
a extração, malware a correr como o mesmo utilizador pode substituir o zip
ou reescrever o próprio `.ps1` nesses caminhos previsíveis; o `.ps1` não é
assinado nem validado antes de executar.

**Impacto concreto:** na maioria das instalações (portátil, pasta gravável
pelo utilizador) um atacante local já podia alterar os binários
diretamente — a janela não acrescenta nada. Mas numa instalação em
`Program Files` (onde o mesmo utilizador não escreve sem administração e o
update corre precisamente porque o utilizador é admin), estes são os
pontos de injeção de binários/comandos na cadeia: conteúdo não assinado
seria extraído para a pasta da aplicação, ou comandos arbitrários seriam
injetados no script staged.

**Sugestão:** escrever zip e script numa pasta própria com nome aleatório
e ACL restrita ao utilizador atual, e re-verificar o SHA256 dentro do
script staged imediatamente antes da extração. O re-hash reduz a janela
de corrida, mas não a fecha: o mesmo utilizador consegue sempre interferir
com ficheiros/processos da sua sessão — a defesa principal é tornar o
alvo imprevisível e menos acessível, não tratá-lo como autêntico.

### 2. `powershell.exe` do updater resolvido via PATH — baixa

**Evidência:** `src/OficinaDiag.Core/Cloud/UpdateChecker.cs:247`
(`FileName = "powershell.exe"`). O script gerado já usa caminhos absolutos
de System32 para `robocopy.exe` e `tar.exe` (linhas 364/386), mas o
lançador do próprio script depende da resolução de PATH.

**Impacto concreto:** um diretório anterior no PATH contendo um
`powershell.exe` hostil (cenário: máquina de bancada com ferramentas de
terceiros que manipulam PATH) executaria código arbitrário no momento da
atualização — com o mesmo poder que o updater tem sobre a pasta da app.

**Sugestão:** lançar
`$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe` por
caminho absoluto, coerente com o que o script já faz para as ferramentas
que invoca.

### 3. PII de clientes em claro no disco local — baixa

**Evidência:** `src/OficinaDiag.Core/Cloud/CloudOutbox.cs` (fila durável
em `%APPDATA%\OficinaDiag\outbox\*.json` com nome, telefone, email e
relatório do cliente, retenção de 30 dias), `src/OficinaDiag.Core/History/ScanHistory.cs`
(seriais/identificadores de aparelhos em `history.jsonl`, retenção de 90
dias por omissão), `src/OficinaDiag.Core/Log/AppLog.cs` (`diag.log` pode
conter seriais e nomes de aparelhos).

**Impacto concreto:** uma máquina de bancada partilhada entre técnicos,
roubada ou vendida sem limpeza expõe dados pessoais dos clientes da loja.
A cifragem existe no projeto — o token Pro já é protegido com DPAPI
CurrentUser em `DiagConfig.cs` — mas não é aplicada a estes dados. A
severidade fica em baixa porque o titular dos dados é a própria loja e a
máquina é dela (não há transmissão a terceiros). A retenção não é
uniformemente limitada: o outbox tem teto fixo de 30 dias/50 itens e o log
roda por tamanho, mas o histórico é configurável e `RetentionDays = 0`
significa **sem limite** (a omissão atual é 90 dias).

**Sugestão:** cifrar outbox e histórico com DPAPI CurrentUser (o padrão já
existe em `DiagConfig.SetShopToken`), ou pelo menos documentar na
política de privacidade que estes ficheiros contêm PII em claro.

### 4. Resíduos de PII em `%TEMP%` se a app morrer a meio — baixa

**Evidência:** `src/OficinaDiag.Core/Devices/AndroidCollector.cs:797-862`
(zips de bugreport — que "contêm dados pessoais do dono do telefone",
como o próprio comentário de `BugreportCrashes.cs:8-9` nota — em
`%TEMP%\oficinadiag-bugreport\`) e `src/OficinaDiag.Core/Devices/IosCollector.cs:564-635`
(crash logs em `%TEMP%\oficinadiag-crash-{guid}\`). A limpeza é feita em
`finally` e a purga de resíduos corre **no início da recolha seguinte**.

**Impacto concreto:** se a app for morta a meio de uma recolha (falta de
luz, crash, Gestor de Tarefas), o zip com PII do cliente fica no temp por
tempo indeterminado — dias ou semanas se o técnico não voltar a correr
essa recolha. O consentimento do cliente (introduzido em #77) cobre a
recolha, não a retenção indefinida por acidente.

**Sugestão:** purgar `oficinadiag-bugreport` e `oficinadiag-crash-*`
também no arranque da aplicação, não só no início da recolha seguinte.

### 5. `http://` não-loopback aceite para a Cloud com mero aviso — baixa

**Evidência:** `src/OficinaDiag.Core/Cloud/DiagConfig.cs:96-107` —
`TryValidateCloudUrl` aceita `http` para qualquer host; `IsInsecureUrl`
existe e a UI avisa (`SettingsDialog.xaml.cs:127`), mas a configuração
fica ativa.

**Impacto concreto:** com um endpoint `http://` configurado, o Bearer
token Pro e os relatórios com PII dos clientes seguem em claro na rede. O
cenário é de configuração deliberada (desenvolvimento/LAN) e o aviso
existe — daí baixa — mas nada impede um erro de configuração persistente
em produção.

**Sugestão:** exigir uma confirmação explícita separada ("compreendo que
o tráfego não é cifrado") ou recusar http não-loopback fora de builds de
desenvolvimento.

### 6. Binários sem assinatura Authenticode — nota (endurecimento)

**Evidência:** `tools/sign-release.ps1` — o pipeline de release assina o
`SHA256SUMS.txt` com ECDSA P-256 offline (desenho forte), mas não há
menção a Authenticode dos executáveis.

**Impacto concreto:** não é uma vulnerabilidade — a cadeia de update está
protegida pela assinatura própria. As consequências são operacionais:
SmartScreen/antivírus sinalizam binários não assinados (fricção com
clientes), e não há verificação de integridade do binário no arranque.

**Sugestão:** quando houver orçamento para um certificado de code-signing
(OV chega), adicionar Authenticode ao `dotnet publish` no release.yml.

---

## Verificado correto (sem achado)

Áreas prioritárias do brief onde a conclusão é **bem implementado** —
incluídas para que conste o que foi verificado e porquê:

**Updater/auto-update** (`UpdateChecker.cs`, 606 linhas — leitura integral):
assinatura ECDSA P-256 verificada **antes** do download, com chave privada
offline fora do CI; anti-downgrade por linha `version` assinada que tem de
igualar o tag e exceder a versão local; `IsTrustedAssetUrl` com validação
estrita (host exato, sem query/userinfo, segmentos exatos); fail-closed em
todos os caminhos de erro; proteção ZipSlip (reparse points + verificação
de fuga de caminho antes de tocar na pasta da app); escaping PowerShell
correto por duplicação de plica; lições do incidente #62 aplicadas
(MAX_PATH, `.bak` envenenado com `/XD`/`/XF`, `/XJ` contra junctions,
guarda de reutilização de PID); staging em pasta com GUID imprevisível;
deteção de MSIX/Store a bloquear self-update; marcador `.update-falhou`
consumido no arranque.

**Execução de processos:** serial de adb validado por whitelist de
caracteres e `ArgumentList` (sem interpolação de linha de comando) em
`AndroidCollector`; UDID iOS validado antes de qualquer invocação;
nomes de pacote validados por regex antes de entrarem em comandos shell
(`AndroidMaintenance`, e revalidação na execução em
`AndroidApps.Validate` — o comando tem de ser byte a byte o esperado);
título de janela do scrcpy sanitizado (aspas removidas) em `ScrcpyMirror`;
`ToolProcess` sem shell, com kill da árvore e timeout em tudo.

**Dados de diagnóstico e telemetria:** envio à loja opt-in com
consentimento explícito (#77); bugreport só com consentimento (contém PII
— o zip é apagado após contagem e só contagens saem); upload de log opt-in
com cauda limitada a 200k; token de sessão do teste on-device redigido nos
logs (`SafeUrl` em `MainWindow.TestBench.cs:96`); escopo do token Pro
mínimo ("diag" — não pode publicar montra nem mexer no WhatsApp da loja);
token legacy sem scope apagado no carregamento.

**Assinatura de release** (`tools/sign-release.ps1`): chave nunca em
plaintext em disco (DPAPI CurrentUser ou PEM com passphrase); validação de
`version`==tag e `commit`==sha do tag no SUMS; recusa de assinar commit
que não seja ancestor de main; recusa de re-assinar release já publicada;
cópia byte a byte do asset (sem conversão de line-endings).

**Comunicação de rede:** HTTPS por omissão; cap de 256 KB em respostas
**no cliente Cloud** (não no updater — este lê metadados/checksums e
transfere o ZIP de atualização fora desse teto); timeouts em todas as
chamadas com teto próprio para o corpo; retry apenas em falhas pré-envio
para endpoints pagos (não duplica cobrança de IA); chave de idempotência
estável por envio; nenhum fallback silencioso para HTTP.

**TestServer (página LAN):** token de sessão aleatório no path; bind
restrito a RFC1918+loopback (VPNs e interfaces públicas excluídas); rate
limiting por IP; teto de clientes concorrentes; payload aplicado com
validação de tipos (`TestResultMapper` — tipo errado não rebenta nem
injetta).

**Relatórios:** HTML escaping sistemático (`HtmlEncode`/`E()`); URLs por
allowlist de esquemas com remoção de caracteres de controlo
(`javascript:` com tabs não passa); tokens CSS por allowlist; markdown do
LLM com `DisableHtml` **e** sanitização de links — o autor previu
explicitamente prompt injection via dados do aparelho; selo SHA-256 de
integridade detetável no documento final.

**WhatsApp:** SQLite sempre `Mode=ReadOnly`; queries fixas; export HTML
com escaping correto dos 5 caracteres; ficheiros de saída com nomes
previsíveis controlados pela app.

**Ficheiros e permissões:** config portable com fallback para AppData em
instalações MSIX; escritas atómicas (tmp+rename) em config/outbox/
histórico; mutex entre processos no histórico.

## Cobertura — ledger dos 86 ficheiros `.cs` de produção

Legenda de profundidade: **integral** = lido na totalidade; **dirigido** =
lido nas zonas de risco (processos, rede, ficheiros, parsing de entrada
externa) com o resto varrido; **varrido** = inspeção estrutural e de
padrões de risco, sem leitura linha a linha (justificação: ficheiro sem
superfície de segurança — lógica pura de domínio/UI).

### OficinaDiag.Core — Cloud (5/5 integral)
- `Cloud/UpdateChecker.cs` — integral (prioridade 1 do brief)
- `Cloud/CloudClient.cs` — integral
- `Cloud/DiagConfig.cs` — integral
- `Cloud/IntakeRules.cs` — integral
- `Cloud/CloudOutbox.cs` — integral

### OficinaDiag.Core — Devices (21/21)
- `Devices/ToolProcess.cs` — integral
- `Devices/AndroidCollector.cs` — dirigido (AdbAsync, bugreport, processos)
- `Devices/AndroidApps.cs` — dirigido (validação de comandos, processos)
- `Devices/AndroidSecurityAudit.cs` — dirigido (só leitura/parsing puro — confirmado)
- `Devices/AndroidDecisions.cs` — varrido (decisões puras sobre strings já parseadas)
- `Devices/IosCollector.cs` — dirigido (RunTool, crash logs, quoting)
- `Devices/IosApps.cs` — dirigido (Exec/udid)
- `Devices/IosDecisions.cs` — varrido (decisões puras)
- `Devices/DeviceDetector.cs` — dirigido (invocação adb/fastboot/idevice)
- `Devices/ScrcpyMirror.cs` — integral (injeção de argumentos — sanitizado)
- `Devices/AdbTunnel.cs` — integral
- `Devices/ServiceModeUsb.cs` — dirigido (WMI só leitura, matching puro)
- `Devices/DeepReading.cs` — integral (parsing puro)
- `Devices/BugreportCrashes.cs` — dirigido (contagem sobre zip; PII → achado 4)
- `Devices/PowerSession.cs` — varrido (análise de amostras, sem I/O)
- `Devices/ModelNameTable.cs` — integral (deserialização de models.json bundled)
- `Devices/DeviceReport.cs` — varrido (modelo de dados)
- `Devices/DeviceMode.cs` — varrido (enumeração/estado)
- `Devices/DeviceIds.cs` — varrido (constantes)
- `Devices/PipelineStages.cs` — varrido (enumeração)
- `Devices/AdbParsing.cs` — integral (regexes de parsing — sem execução)

### OficinaDiag.Core — restantes projetos (20/20)
- `Reports/ReportBuilder.cs` — integral (geração HTML — escaping confirmado)
- `Reports/ReportIntegrity.cs` — integral
- `Reports/InsuranceForm.cs` — varrido (modelo)
- `Reports/LabelLayout.cs` — varrido (layout)
- `History/ScanHistory.cs` — integral (PII em disco → achado 3)
- `Cloud` — ver acima
- `WhatsApp/WaStore.cs` — integral (read-only)
- `WhatsApp/WaIosReader.cs` — dirigido (queries fixas, streaming)
- `WhatsApp/WaHtmlExport.cs` — integral (escaping confirmado)
- `WhatsApp/WaContacts.cs` — varrido (lookup de agenda)
- `Tests/TestServer.cs` — dirigido (token, bind, rate limit — confirmado)
- `Tests/TestResultMapper.cs` — integral (validação de tipos confirmada)
- `Tests/PerfProfile.cs` — varrido (análise)
- `Tests/PerfPageStats.cs` — varrido (parsing com validação de tipos)
- `Maintenance/AndroidMaintenance.cs` — integral (validação de pacotes confirmada)
- `Maintenance/MaintenanceParsing.cs` — dirigido (IsValidPackageName — confirmado)
- `Maintenance/MaintenanceDiff.cs` — varrido (comparação de snapshots)
- `Maintenance/MaintenanceModels.cs` — varrido (modelos)
- `Grading/Grader.cs` — varrido (lógica de graus)
- `Grading/ChecklistMarks.cs` — varrido (lógica de marcas)
- `Health/HealthScore.cs` — varrido (pontuação)
- `Templates/ServiceTemplates.cs` — varrido (catálogo estático)
- `L10n.cs` — varrido (tabelas de strings — interpolação sem HTML)
- `Log/AppLog.cs` — integral (rotação; PII → achado 3)
- `Log/FailureGuard.cs` — varrido (guarda de repetição)
- `Ui/WindowFit.cs` — varrido (dimensionamento)
- `PackagePaths.cs` — integral (constantes)

### OficinaDiag (app WPF) — 40/40
- `MainWindow.Update.cs` — integral
- `MainWindow.Devices.cs` — integral (validação de serial)
- `MainWindow.Reports.cs` — integral (UseShellExecute só .html)
- `MainWindow.TestBench.cs` — dirigido (redação do token nos logs — confirmada)
- `MainWindow.Perf.cs` — dirigido (mesmo padrão do TestBench)
- `MainWindow.Cloud.cs` — dirigido (token DPAPI, upload de log)
- `MainWindow.Mirror.cs` — dirigido (lançamento scrcpy via CreateProcessInfo)
- `MainWindow.Scan.cs` — dirigido (orquestração; audit Pro gated por token)
- `MainWindow.xaml.cs` — varrido (inicialização, adb path bundled)
- `MainWindow.Apps/Busy/Maintenance/Pipeline/Service/WindowFit` — varridos (orquestração de UI sobre o Core já revisto)
- `SendDialog.xaml.cs` — integral (hyperlink estático, consentimento)
- `SettingsDialog.xaml.cs` — dirigido (aviso http — achado 5)
- `TokenDialog.xaml.cs` — dirigido (token mascarado)
- `AppManagerDialog.xaml.cs` — dirigido (fluxo de desinstalação → validação no Core)
- `IosAppDialog.xaml.cs` — dirigido (confirmação explícita)
- `MaintenanceDialog.xaml.cs` — dirigido (plano explícito do técnico)
- `App.xaml.cs`, `AssemblyInfo.cs` — varridos
- `BenchPanel/ComparePanel/PerfPanel.xaml.cs` — varridos (painéis de UI)
- `ChecklistDialog/InsuranceDialog/ServiceDialog.xaml.cs` — varridos (diálogos de formulário)
- `QrWindow.xaml.cs` — varrido (render do QR)
- `Reports/LabelPrinter.cs` — dirigido (PrintDialog WPF nativo)
- `ScopeView.cs` — varrido (render)
- `ThemeManager.cs` — varrido (temas)
- `IInteractiveSession.cs` — varrido (interface)

## Não avaliado

- **Vulnerabilidades de dependências de terceiros** (Markdig,
  Microsoft.Data.Sqlite, System.Management) — fora de âmbito conforme o
  SECURITY_MODEL; o Dependabot está ativo (ex.: #78).
- **tools/fetch-tools.ps1** e a proveniência dos binários bundled
  (adb/scrcpy/libimobiledevice) — o script não foi auditado; a cadeia de
  confiança é "binários de terceiros embalados no zip assinado". A
  assinatura do release cobre o conteúdo, mas a verificação da proveniência
  upstream dos platform-tools/scrcpy merecia revisão própria.
- **Ficheiros XAML** (`.xaml` sem code-behind) — markup de UI sem lógica;
  os code-behind correspondentes estão no ledger.
- **testes** (`tests/`) — excluídos por definição do brief.
- **Segurança da OficinaOS Cloud** (o endpoint) — auditada em documento
  próprio (`oficinaos-cloud`); aqui só o cliente.
- **Ataques físicos à máquina de bancada e engenharia social** — fora de
  âmbito conforme o modelo de ameaças.

## Conclusão

Postura de segurança **invulgarmente boa** para uma aplicação desktop
desta classe: as frentes clássicas de compromisso (cadeia de update,
injeção de comandos, deserialização, telemetria) estão tratadas com
defesa em profundidade e evidência de revisões adversariais anteriores —
incluindo antecipações raras como prompt injection no relatório de IA e
redação do token de sessão nos logs. Os cinco achados baixos são de
endurecimento local, nenhum explorável sem pré-compromisso da máquina ou
configuração deliberada. Nada nesta auditoria bloqueia o uso atual;
recomenda-se tratar os achados 1 e 2 na próxima iterção do updater por
serem os únicos que tocam na cadeia de atualização.
