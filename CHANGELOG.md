# Changelog

Formato: [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/).
Versões seguem o tag `v*` do release.

## Unreleased

## v0.5.0 (2026-12-29)

- Ao pôr a morada, o programa leva pelo cabo o mapa das ruas à volta de casa, e a Coruja 3.5.2 passa a dizer o
  caminho a pé sem internet. O mapa descarrega-se uma vez para o computador e serve para os telemóveis seguintes
  da mesma zona, em qualquer país. Mapa: © colaboradores do OpenStreetMap.
- A limpeza antes da Coruja já não desliga o Google Maps, que o botão «LEVAR-ME A CASA» usa. Ao pôr a morada, o programa
  volta a ligá-lo se estiver desligado, e avisa se não estiver instalado.
- Em Reparar e Entregar, as ações ficam à vista enquanto lês. O relatório distingue melhorias parciais de resultados confirmados e mostra a leitura atual mesmo sem comparação.
- Ao pôr a morada, já não é preciso copiar coordenadas: o programa apanha o sítio da casa do Google Maps.
- «Põe a morada na Coruja» já não é tomado por um pedido para instalar a Coruja outra vez.
- A instalar a Coruja, o assistente pergunta a morada de casa, para a Coruja ajudar a pessoa a voltar. A morada
  fica no programa e no telemóvel: a IA não a vê, e não vai na conversa copiada. Também se põe ou muda depois, pedindo ao assistente.
- Ao pôr os contactos, escolhe-se quem pode saber por SMS onde a pessoa está.
- O Assistente mostra melhor o progresso, dá mais espaço às confirmações e permite retomar a conversa após uma falha de ligação.
- A instalar o sistema de um Samsung, a conversa diz o que se está a passar: a verificar os ficheiros, que
  parte se grava, a percentagem medida e quando já se pode tirar o cabo. Se encravar antes de começar a
  gravar, o programa para sozinho ao fim de um minuto e diz que o telemóvel não foi alterado. Se o
  telemóvel voltar a pedir autorização para este computador, a conversa diz-te para a aceitares.
  Enquanto espera que o telemóvel arranque, tens o botão «Deixar de esperar», e ao fim de 15 minutos desiste sozinho.
- A tirar aplicações, a conversa diz qual vai e quantas faltam. Em qualquer passo que passe dos cinco
  segundos aparece há quanto tempo dura, para se ver que o programa não parou.
- Quando a IA demora ou falha, o programa insiste mais tempo e diz que está a tentar outra vez. Se desistir, já
  não diz que o telemóvel ficou como estava: o que foi feito mantém-se.
- Enquanto o assistente trabalha num telemóvel que está a reiniciar, outro que esteja ligado já não lhe
  fica com o lugar.
- Na conversa, «Copiar tudo» leva também os avisos e as tuas respostas, e Ctrl+A apanha a conversa toda.
- Na conversa, arrastar o rato já marca várias mensagens seguidas, e Ctrl+C ou o botão direito copiam só o que
  está marcado. A morada, os telefones e os códigos continuam a sair tapados.
- Assistente IA: a caixa diz «Escreve aqui o que precisas» em todos os perfis, em vez de perguntar pela avaria.
- O menu agrupa as ferramentas por tarefa e o botão «Voltar» da Bancada leva-te ao ecrã de onde vieste.
- Sistema oficial de um Samsung: escolhe-se entre manter os dados e apagar tudo. Apagar pede dois «sim» e
  avisa para tirar antes a conta Google ou Samsung. Depois dos dois «sim», a instalação já não fica parada
  à espera de uma confirmação que não se via.
- Versão nova do Diag: o Início avisa em todos os perfis, com «Atualizar» e «Mais tarde», e o programa volta
  a ver de 6 em 6 horas. Nunca se fecha a meio de uma leitura, de um teste ou de uma instalação.
- «Verificar espionagem», no diagnóstico de um Android: o programa procura apps espiãs conhecidas, sem
  internet, e diz o que fazer a seguir e quem pode ajudar. O resultado fica só neste ecrã, nunca vai em
  relatórios nem para a Cloud. As apps de localização e controlo parental aparecem à parte.
- «Verificar espionagem» reconhece também uma app espiã que mudou de nome, pela assinatura de quem a fez,
  nas apps que não vieram da Play Store. Se não conseguir ler a assinatura de alguma, diz qual ficou por
  verificar.
- O assistente com IA não vê nem tira as apps que «Verificar espionagem» procura: manda a pessoa a esse
  ecrã, onde estão os avisos de segurança.
- Mais de 14 mil modelos Android aparecem com o nome comercial em vez do código, mesmo quando o
  telemóvel não o diz. Se o mesmo código tiver vários nomes, o programa mostra o código.
- iPhone com iOS 27: a temperatura da bateria, a referência, a região e a cor do aparelho voltam a
  aparecer. A Apple mudou o sítio de umas e fechou o caminho antigo das outras.
- Assistente IA num iPhone: lê a bateria e as falhas durante a conversa, sem precisar de outro
  diagnóstico, e deixa de mandar mexer no cabo quando a leitura não existe nesse telemóvel.
- iPhone: as estatísticas da Apple já não contam como falhas de aplicações, e uma corrente que o iOS 27
  dá sempre igual deixa de aparecer. Quando o iPhone não diz se está a carregar, o programa também não
  o afirma, e uma cópia de falhas que pare a meio avisa que a lista pode estar incompleta.
- Android: o desgaste da memória lê-se também nos modelos com UFS, e o programa avisa quando a memória
  está perto do fim. Mostra ainda se o próprio Android está a travar por causa do calor. Muitos
  telemóveis não deixam ler o desgaste, e nesses o programa diz que não está disponível.
- Assistente IA: cada pergunta mostra as suas respostas em botões, por exemplo «Sim» e «Não».
  «Já está» fica só para o que se faz à mão no telemóvel, e o botão da conversa diz «Enviar».
- Assistente IA: a lista de aplicações a tirar usa os nomes verdadeiros das mais comuns. O nome
  técnico só aparece no perfil Técnico ou quando o programa não conhece a aplicação.
- Leitura do telemóvel: uma falha de um instante a listar os aparelhos ligados já não conta como
  cabo desligado, e a leitura deixa de ser cancelada com o telemóvel ligado. Um atraso solto também
  já não reinicia a ligação a meio, e as respostas do telemóvel deixam de se atrasar durante a
  recolha do relatório de falhas.
- A janela já não ocupa quase todo o ecrã nos monitores grandes: abre no máximo a 1280 por 800.
- Reparar: quando o NFC falha sem parar, aparece aqui com o passo de o desligar para confirmar a causa.
  Sem problemas a resolver, o ecrã mostra o que foi verificado e a manutenção que se pode fazer.
- Sistema: o IMEI, o número de série e os outros identificadores aparecem inteiros a quem está
  ao computador. Continuam fora do «Mostrar ao cliente», do assistente e do que segue para a IA.
- Oferta de Natal: a análise completa com IA pode ser pedida sem conta e sem código da loja,
  3 vezes por dia em cada computador, até 16/01/2027 ou até o saldo da oferta acabar. O aviso
  de privacidade continua a aparecer antes de enviar. Quando a oferta termina, o programa
  diz isso e volta a pedir o código.
- Falhas repetidas do sistema: o programa diz que componente falha (NFC, Bluetooth, Wi-Fi,
  câmara, som ou rede móvel) quando a maioria das falhas lidas é dele, e o cartão deixa de se
  chamar «Temperatura». O teste gráfico e a biometria também ficam com o seu nome.
- Ciclos de carga lidos nos Samsung que os guardam noutro sítio.
- «Mostrar ao cliente» mostra o modelo e o que já se encontrou, mesmo com verificações por
  fazer. «Reparar» deixa de dizer que não há problemas quando há pontos sem passo automático.
- Assistente IA: numa queixa de lentidão, liga as falhas repetidas e a memória ao problema e
  diz o passo seguinte.
- «O telemóvel não liga», no Início: o programa ouve o cabo e diz se o computador vê o
  telemóvel, se ele falha a identificar-se, se liga e desliga sozinho ou em que modo de
  serviço está. Traz guias para entrar e sair dos modos Samsung Download, iPhone em
  recuperação e em DFU e Android em Fastboot, e no perfil Técnico também Qualcomm EDL e
  MediaTek. Confirma quando o telemóvel entrou no modo. Não envia nada ao telemóvel.
- Bateria Android: a capacidade aprendida deixa de ser o valor de fábrica, um contador de
  ciclos a zero já não passa por bateria nova, e o «sem avaria» do Android deixa de valer
  100 pontos. As falhas de sistema são contadas em mais aparelhos.
- Leituras Android: um cartão SIM inutilizado já não aparece como telemóvel bloqueado à
  operadora, os telemóveis de empresa com perfil pessoal passam a ser reconhecidos, e a
  percentagem da bateria deixa de contar como temperatura do processador.
- Leituras Android: a tensão da bateria deixa de mostrar 5000 V, uma bateria cheia já não
  aparece como porta de carga avariada, e o que não se conseguiu ler (gestão remota,
  contas, sensores, registo de falhas) fica por confirmar em vez de contar como bom.
- Assistente IA: a pergunta sobre vender passa a contar com o bloqueio de operadora, o
  sistema modificado e as falhas graves; sem telemóvel ligado, pede para o ligar em vez de
  oferecer testes. Na página da bateria, a pergunta acompanha a falha que lá está.
- O que se vê a olho abre a inspeção, em qualquer área. A comparação volta a mostrar as
  pontuações por categoria, e mais textos ficam traduzidos em inglês, espanhol e francês.
- Terminar a sessão limpa também a carga e a temperatura do telemóvel anterior.
- Em português, o programa e as páginas de teste do telemóvel passam a tratar por «tu».
- O diagnóstico cabe no ecrã sem rolar, dos portáteis de 1366x768 aos monitores de
  2560x1440: em ecrãs baixos as linhas juntam-se, as medições passam para baixo do
  telemóvel e os dados do aparelho para «Mais opções», que agora abre fechada também
  no perfil Técnico.
- Primeira utilização numa janela pequena: o telemóvel mostra o que cada opção oferece,
  a escolhida leva um visto e o «Continuar» fica junto das opções. Depois de escolher, a
  janela cresce para o tamanho normal, no mesmo monitor.
- Animações que mostram o que está a acontecer: a ficha encaixa e o ecrã do telemóvel
  acorda; durante a leitura corre luz no cabo e o ecrã enche com a percentagem real;
  no fim o telemóvel vai para o resumo e os problemas acendem um a um; as páginas da
  bateria e da temperatura mostram o interior com os valores medidos; na entrega, o
  valor antigo dá lugar ao novo quando a nova medição confirma a reparação. Param se a
  leitura parar e desligam-se com as animações do Windows.
- Diagnóstico por áreas e Assistente IA. O separador «Estado» passa a
  «Diagnóstico»: à esquerda a lista das partes do telemóvel, ao centro o resumo
  ou a página de cada parte, com o que foi medido em linguagem simples (o perfil
  Técnico vê também o nome técnico). À direita o Assistente IA: diz-se a queixa e
  ele mostra as medições que a explicam e o próximo passo. As respostas são
  regras locais sobre o relatório; nada sai do PC e nada muda no telemóvel sem
  confirmação. A análise completa por IA (Pro) continua a existir, no mesmo painel.
- Janelas e monitores: escala própria em cada ecrã, diálogos que nunca passam da
  área útil, com os botões sempre à vista, e a janela reabre no monitor certo.
- Textos nas quatro línguas sem travessões nem símbolos, letra mínima de 13,
  ícones de estado desenhados e barras de deslocamento finas nos dois temas.
- Espelho de ecrã Android (Fase F.10 do plano Diag Pro): novo botão
  «Espelho» na vista principal, ativo só com Android `ready` — sem
  depuração USB ativa o scrcpy não arranca, por isso o botão fica
  desativado até o detetor confirmar o aparelho. Lança o scrcpy da
  release oficial com `-s <serial>` e janela própria (título com o
  serial); o `ADB` do processo aponta para o adb do platform-tools
  bundled, evitando a guerra de versões do servidor adb com o detetor.
  É espelho, não controlo remoto: fecha-se pela janela do scrcpy e o
  botão volta a ficar pronto. O binário chega por
  `tools/fetch-tools.ps1` (zip win64 v5.0.1 da release oficial pinado
  por SHA-256 — o upstream publica SHA256SUMS), ~26 MB no pacote, com a
  `LICENSE.txt` Apache-2.0 a viajar junto; nunca versionado no git.
  Feature local-first: o Pro é enforced pela cloud (402 por módulo /
  token scoped) e não existe gate client-side para ferramentas locais —
  mesmo padrão de bancada/perfil/limpeza. Se um dia se quiser Pro, o
  desenho é um endpoint de entitlement na cloud, não flag local.
- Inventário de apps iOS (Fase D.5 do plano Diag Pro): o scan iOS corre
  agora `ideviceinstaller -l -o list_all,xml` — o serviço
  com.apple.mobile.installation_proxy por trás é o mesmo que o iTunes
  usa, por isso funciona sem jailbreak — e grava checks `ios.apps.*`:
  total de apps (utilizador vs sistema), espaço estimado ocupado (soma
  Static+DynamicDiskUsage) e maiores consumidores. iOS que não reporta
  uso por app, aparelho bloqueado ou serviço indisponível fica
  `skipped`/`info` com a razão — nunca "0 apps" inventado. O botão Apps
  passa a abrir também para iOS: novo gestor com inventário pesquisável
  e filtros utilizador/sistema que permite **desinstalar apps de
  utilizador** com confirmação — a prova é a app desaparecer da relista,
  porque o ideviceinstaller sai com código 0 mesmo quando o serviço
  falha; só apps `User` passam (sistema fica protegido) e o bundle id é
  validado por reverse-DNS estrito antes de tocar na linha de comando.
  `security.mdm`/`security.findmy` ganham instruções guiadas no iPhone e
  os domínios lockdown consultados; Find My continua honestamente
  `skipped` — não existe domínio que o exponha por USB.
- Perfil de desempenho/bateria (Fase C do plano Diag Pro): novo botão
  «Perfil» na vista principal abre uma janela dedicada com stress leve
  WebGL/Canvas2D na página do aparelho (`perf-test.html`, sessão própria do
  TestServer, ~5 min por defeito — 5/7/10 min ou 1–15 editável; o tempo
  corre só com o ecrã visível — tempo oculto é descontado e reportado).
  Durante a stress a telemetria SCAN+ corre no host: corrente/tensão,
  temperatura da célula vs SoC, quedas USB (`UsbDropCounter`) e frequência
  de CPU no Android (`cpu_freq` via ADB). A página devolve motor usado,
  frames, fps médio/pior janela e segundos ativos — junta-se às medições
  do host e grava checks `perf.*` — `perf.workload`, `perf.thermal`,
  `perf.current`, `perf.throttle`, `perf.battery`, `perf.usb` — que
  aparecem no relatório e na comparação antes/depois (repetir após a
  manutenção dá prova mensurável de autonomia). Sem stress confirmado
  pela página, as métricas de carga ficam em contexto (nunca warn);
  métrica não exposta pelo dispositivo fica `skipped`, nunca `fail`.
  Preservado entre rescans e sincronizado com o histórico (o antes/depois
  vê o perfil do "antes").
- Teste no aparelho: nova fase **testes avançados** na página on-device —
  câmara frontal/traseira (getUserMedia + confirmação visual), stress WebGL
  de ~3 s (`test.gpu`), geolocalização com timeout (`test.gps`), brilho via
  `screen.brightness` e taxa de amostragem de toque por
  `PointerEvent.getCoalescedEvents` (`test.touchrate`). Regra dura mantida:
  API ausente ou permissão recusada → `skipped`, nunca `fail` por limitação
  de plataforma (iOS Safari em HTTP LAN fica quase todo em skip). Os checks
  entram no health score na categoria "teste no aparelho". Fase B.3 do
  plano Diag Pro.
- Saúde do aparelho: novo **health score 0–100** (`OficinaDiag.Health`) —
  índice de vitrine que soma bateria, armazenamento, segurança,
  estabilidade, temperatura e teste no aparelho. Não substitui o grau A–D:
  checks ausentes/skipped saem do cálculo (o peso redistribui, logo um
  iPhone com menos dados visíveis não é penalizado). Aparece na janela
  (percentagem + etiqueta Saudável/Razoável/Preocupante), no relatório
  HTML/JSON como checks `health.*` com breakdown por categoria, na vista
  cliente e na etiqueta antes/depois do comparar scans. Fase A.2 do plano
  Diag Pro.
- Relatórios: o HTML exportado segue agora o tema escolhido em Opções —
  Moderno (claro, Segoe UI, acentos azuis), Terminal (verde-fósforo) ou
  Windows 95 (claro, Tahoma). Aplica-se ao relatório normal e ao relatório
  IA; os relatórios de cliente e seguradora mantêm o layout próprio.
- Tema: **Moderno é o novo defeito** numa instalação limpa (antes:
  Terminal). A escolha guardada continua a ser respeitada.
- Scan: a janela deixava de responder durante a coleta — os `WaitForExit`
  síncronos dos coletores corriam na UI thread; a coleta passou para o
  thread-pool.
- Relatório IA: os logs do scan passam a ir limitados (80 linhas/14KB
  Android, 14KB iOS) — a Groq devolvia 413 (tokens/pedido) e o relatório
  falhava com 502.
- Emparelhamento: "guardar neste PC" vem ligado por defeito no diálogo do
  código — sem isto o token só vivia em memória e o código (uso único) não
  o repunha ao fechar a app.
- Scan USB: o detetor Android **nunca viu um device em Windows** — o
  `adb.exe` emite CRLF e o regex `(\w+)$` multiline não casa (`$` ancora
  antes do `\n`). Fix `\r?` + `ParseAdbDevices` extraído e provado com
  bytes reais do adb (CRLF e LF).
- Release/dev: o iMobileDevice-net copia natives de ~21 RIDs para o
  output; o novo target `StripForeignNativeRuntimes` deixa só `win-*` —
  menos ~20 dirs de peso morto e fim dos alertas Defender
  `Exploit:MacOS/LimeRain` (libirecovery macOS) nas máquinas dos clientes.
- WhatsApp: primeiro incremento do módulo de migração/resgate
  (`OficinaDiag.WhatsApp`) — inspetor read-only que deteta a variante da BD
  (ChatStorage iOS vs msgstore Android), versão do modelo Core Data,
  integridade e contagens; leitor streaming de `ChatStorage.sqlite` e export
  para HTML legível (um ficheiro por conversa + índice). Provado contra uma
  BD real de WhatsApp Business (1.43M mensagens / 2567 conversas).
  Sem UI ainda — o wiring Pro/UI e a conversão são fases seguintes.
- Release: o pacote win-x64 deixa de sair incompleto em silêncio — o workflow
  falha antes do draft se o zip não existir, não abrir, ou se faltar
  `OficinaDiag.exe`, `tools/platform-tools/adb.exe`, `Data/models.json` ou
  `Tests/wwwroot/device-test.html`.
- Updater: os ficheiros do pacote (exe, `adb`, `models.json`, página do teste)
  vêm de `PackagePaths` (verificado contra a lista do pacote e o `AssemblyName`
  do csproj) em vez de caminhos escritos à mão.
- Limpar a cache de aplicações escolhidas passa a exigir Android 13 ou superior. Antes disso
  o Android ignora a opção «só cache» e apagaria todos os dados da aplicação; o Diag deixa
  de propor a ação e o próprio telemóvel recusa o comando.
- Os Samsung em modo Download passam a ser reconhecidos nos computadores com o driver
  oficial da Samsung instalado.
