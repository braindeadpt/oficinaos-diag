# OficinaOS Diag · Auditoria de produto, UX e interface

**19 de dezembro de 2026 · [main b1228fa](https://github.com/braindeadpt/oficinaos-diag/commit/b1228fa787c041d5459301a3ae2c89ad3833a57c) · Proposta para decisão**

[Abrir estudo interativo](estudo-estado.html) · Na cópia local, abra o HTML no navegador. Compare a captura anterior ao redesenho com a proposta, escolha «Mostrar ao cliente» e experimente os três resultados em «Verificação». A simulação usa dados fictícios e ilustra uma parte do percurso.

## Decisão recomendada

Preservar a identidade do redesenho e organizar o produto em torno da **sessão de um aparelho**. Quem está ao balcão deve reconhecer o aparelho, explicar o que se mediu e saber que decisão tomar a seguir. Hoje, a mesma palavra ou o mesmo sinal gráfico pode ter significados diferentes entre ecrãs. A dificuldade agrava-se quando se troca o cabo, se interrompe um teste ou se passa o ecrã ao cliente.

Começaria por três situações que podem destruir a confiança numa demonstração real. Uma falha que se mantém pode acabar em «Reparação confirmada». Um aparelho por autorizar pode deixar no ecrã o relatório do anterior. Um envio à loja chamado «Criar ficha» pode ficar em fila sem confirmação visível no Balcão.

**Âmbito.** Inspeção estática da aplicação WPF e do Core, da integração com o [OficinaOS](https://github.com/braindeadpt/OficinaOS/blob/main/docs/ecosystem.md#diag-intake--ai-reports-modules), das alterações DG-UX1–4 e das correções seguintes, incluindo a [sessão com o A10](https://github.com/braindeadpt/oficinaos-diag/pull/99). Comparação visual de três [maquetas](redesenho/) com 19 [capturas de referência do CI](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/) em temas e tamanhos diferentes. As capturas usam cenários independentes e dados de exemplo. Uma captura com adb ausente não prova que o pacote distribuído está incompleto.

Os achados indicam o que se observa nas imagens ou se deduz diretamente do código. As sequências com cabo, janelas, foco, rede e hardware são casos a reproduzir. A auditoria não mede tempos reais de utilização, não certifica acessibilidade e não substitui sessões com técnicos, clientes ou aparelhos físicos. Os critérios adiante são metas propostas.

**Verificação efetuada.** Passaram os 149 testes .NET selecionados pelas famílias DGUX, DeliveryPlanner, ResolutionPlanner, ChecklistMarks, ReportMerge e L10nAndThemes, além dos 29 testes Node em `tests/device-test`. Verifiquei em jsdom a troca de vistas e os três resultados da maqueta. As suites existentes não cobrem todos os cenários abaixo. O [plano técnico anterior](../internal/plan-nota10/STATUS.md) documenta as correções históricas. Esta revisão centra-se na experiência após o redesenho.

## O produto visto pelos três perfis

| Perfil | Decisão principal | Percurso recomendado | Conteúdo secundário |
|---|---|---|---|
| Particular | O que se passa com o meu telemóvel? | Ligar → ver resultado → completar teste ou guardar → enviar à loja se quiser | Coruja acessível diretamente em «Preparar para um familiar» |
| Balcão | O que posso explicar e registar com o cliente? | Identificar → inspecionar → mostrar → enviar pedido ou entregar relatório | Venda e reparação como motivos explícitos. Impressão e seguradora em Documentos |
| Técnico | Como confirmar a avaria e provar o resultado? | Identificar → testar → intervir → repetir os testes afetados → comparar → entregar | Ferramentas de bancada, registo e histórico de ações sempre recuperáveis |

O perfil escolhe a densidade e o vocabulário. A existência de relatório, a ligação USB, a autorização do aparelho, o consentimento técnico e o acesso a serviços na Cloud são condições independentes. Mudar de perfil deve conservar a tarefa, o aparelho, o rascunho e o foco quando a tarefa continua permitida.

### Fronteiras que a interface deve tornar evidentes

| Ação | Onde termina de facto | Como lhe chamaria |
|---|---|---|
| Leitura USB e inspeção física | Relatório e histórico local | Guardar diagnóstico neste PC |
| Exportação técnica | HTML ou JSON do diagnóstico | Exportar dados técnicos |
| Envio com código de loja | Cloud → Pedidos na aplicação da loja → conversão posterior numa reparação | Enviar diagnóstico à loja / Enviar pedido |
| Análise por IA | Relatório gerado na Cloud com consentimento e acesso adequado | Gerar relatório com IA |
| Juntar ao orçamento | Chave local `service.quote.*` no diagnóstico | Anotar para orçamento |
| Entregar ao cliente | Carimbo local `service.delivery` desta leitura | Registar entrega neste PC |
| Coruja | Fluxo Android próprio, com verificação de acesso, preparação e instalação | Preparar instalação da Coruja |

Manter o diagnóstico local utilizável sem conta. Distinguir o código de destino da loja, o emparelhamento do posto e o vale de instalação. Cada um serve um propósito diferente.

## Onde a direção visual funciona

O mapa numerado do aparelho e a vista para o cliente dão ao produto uma identidade que vale a pena aprofundar. Há uma relação útil entre a localização do problema e a conversa no balcão. Preservaria a família Archivo nos títulos, Segoe UI nos controlos, os dois temas, o acesso por teclado da inspeção e as avaliações separadas de funcionamento e aspeto. Usaria a [vista do cliente](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/cliente-claro.png) como referência de composição pela escala da informação e pela ausência de comandos concorrentes.

| Referência visual | O que se perdeu ou já estava confuso | Direção |
|---|---|---|
| [Início aprovado](redesenho/01-inicio.png) · [WPF](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/main-escuro.png) | A ilustração encosta à esquerda, deixa um vazio largo e o título isola «USB» na linha seguinte. A mensagem de ferramenta em falta fica no rodapé. | Centrar a composição como um conjunto. Título curto «Ligue o telemóvel por USB». O estado real da ligação substitui a instrução genérica. |
| [Estado aprovado](redesenho/02-estado.png) · [WPF](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/estado-claro.png) | Os dois comandos ficaram brancos. A faixa de IA e os selos ganham destaque. O teste pendente entre os bons já vem da maqueta. | A falha concreta dá o título. Um botão azul para avançar. Nota pequena junto à cobertura. IA dentro do problema relevante. |
| [Resolver aprovado](redesenho/05-resolver.png) · [WPF](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/resolver-claro.png) | O botão para as ações de software vem depois da proposta de hardware. A maqueta atribui uma causa específica que a medição pode não demonstrar. | Agrupar seleção e comando. Mostrar em separado o que foi observado, a hipótese e como verificar o resultado. |

## Achados e provas

**P0** indica risco de decisão errada, operação sobre o alvo errado ou partilha imprevista. **P1** indica interrupção de uma tarefa ou perda de confiança. **P2** trata de consistência e eficiência. Os caminhos WPF partem de [src/OficinaDiag](../../src/OficinaDiag/) e os de domínio de [src/OficinaDiag.Core](../../src/OficinaDiag.Core/).

### P0 · Corrigir antes de promover o novo fluxo

**01 · Existir um diagnóstico anterior basta para confirmar uma reparação.** Em `Views/DeliveryView.xaml.cs:55–98`, o título depende de `HasPrevious`. Em `Views/DeliveryView.xaml:23`, o visto é fixo. Em `Presentation/DeliveryPlanner.cs:34–85`, um resultado que passa de falha para ignorado pode ganhar o visto de melhoria. A primeira chave disponível para «Ecrã» pode ainda ser diferente entre as leituras. `MainWindow.Redesign.cs:302–311` procura outra leitura do mesmo número de série, sem provar que é a entrada da intervenção.

*Prova a automatizar.* Comparar toque com falha → mesma falha, falha → ignorado, toque com falha → só teste de imagem aprovado, sem anterior e falha → toque aprovado. Só o último caso prova que o toque passou. Usar «Sem comparação», «Falta repetir o teste», «A falha mantém-se» ou «Toque verificado». Distinguir melhoria parcial, agravamento e confirmação do conjunto intervencionado. Reservar «Na entrada» para uma leitura explicitamente associada à intervenção. Permitir registar devolução sem reparação com texto próprio.

**02 · O aparelho ligado e o relatório visível podem divergir.** `MainWindow.Devices.cs:74–154` troca o alvo e conserva o relatório. `MainWindow.Redesign.cs:171–189,419–440` obtém a identidade do relatório e a ligação do aparelho ativo. A instalação em `MainWindow.CorujaInstall.cs:55–94,183–190` usa o serial ativo e pode obter o modelo do relatório anterior. A manutenção já verifica a correspondência em `MainWindow.Maintenance.cs:45–51`. O envio pede confirmação quando divergem. É um risco demonstrável no código, sem evidência de uma instalação indevida já ocorrida.

*Prova a automatizar.* Ler A, desligar, ligar B sem autorização, cancelar ou falhar a leitura e tentar uma intervenção. Mostrar «Relatório guardado de A» e «B aguarda autorização». Bloquear operações no aparelho enquanto não houver correspondência inequívoca. Revalidar o alvo após esperas assíncronas e antes de avançar. Continuar a permitir ler e exportar o relatório de A. Tratar mudanças de modo USB segundo as regras de identidade já existentes.

**03 · A vista do cliente pode dar uma garantia excessiva.** `Presentation/DeviceStatePresenter.cs:230–275` filtra corretamente dados restritos, mas calcula o título apenas com as falhas físicas visíveis. Uma falha apenas de segurança pode produzir «Está a funcionar bem». O [teste atual](../../tests/OficinaDiag.Tests/DGUXStateTests.cs#L354) valida a ocultação de marcadores e problemas. Acrescentar uma asserção para o veredicto. Preservar a privacidade com «A avaliação ainda precisa de validação pela loja», sem indicar a natureza da restrição. Para cobertura incompleta, dizer «Sem falhas nos testes concluídos» e indicar a pendência.

**04 · O QR e o ficheiro do cliente têm um âmbito diferente da vista apresentada.** `MainWindow.Reports.cs:27–77` usa `ToClientHtml`. Em `Reports/ReportBuilder.cs:643–746`, entram série, notas e fotografias quando existem. A comparação de Entregar não é passada ao gerador, que recebe apenas a leitura atual. A comparação de manutenção que pode existir é distinta. O texto em `L10n.cs:531–532` promete «antes e agora».

*Correção proposta.* Mostrar uma pré-visualização comum ao QR e ao ficheiro, com resumo dos campos incluídos. Tornar dados identificativos, notas e fotografias escolhas explícitas. Incluir a mesma comparação validada no ponto 01 ou chamar-lhe «Relatório do diagnóstico atual». Testar com notas internas e fotografia fictícia. Verificar o conteúdo final do HTML e do QR, além do ecrã.

**05 · A preparação da Coruja mistura perda de dados com vantagens.** Na [captura Instalar](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/instalar-claro.png), o requisito de reposição de fábrica aparece com visto verde. `Views/InstallView.xaml.cs:48–54,86–126` reutiliza o texto promocional de IA e pinta os requisitos como positivos. `L10n.cs:931,1068–1070` diz que dispensa vale, mas o código em `MainWindow.CorujaInstall.cs:75–87` exige vale ou loja depois de perguntar pela reposição. O diálogo pede que o utilizador confirme a preparação manual. O primeiro clique não apaga o aparelho.

*Correção proposta.* Validar primeiro o acesso e a compatibilidade possível sem alterações. Aviso independente «A reposição de fábrica apaga os dados» acima de «Ver requisitos». Explicitar o que já deve estar feito, qual é o aparelho e quando é possível sair. Manter as confirmações e verificações da receita. Sem acesso, oferecer «Ligar à loja» e «Introduzir vale» antes das instruções de reposição. Nunca inferir preço a partir de uma frase fixa.

### P1 · Tornar o percurso previsível

| ID | O que acontece | Mudança e prova de aceitação |
|---|---|---|
| 06 · Resultados | [SIM por testar entre os bons](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/estado-claro.png). `Components/StatusGrid.xaml.cs:57–106` agrupa tudo o que não é aviso ou falha. Estado conta testes executados e exclui `info`. Entrega conta sucessos e inclui `info` em «Testes» (`DeviceStatePresenter.cs:166–189`, `DeliveryPlanner.cs:70–94`). | Distinguir «Precisa de atenção», «Por testar», «Testado sem falhas» e «Medições». Separar feitos de aprovados. No mesmo relatório, as duas vistas devem explicar os mesmos totais. Conservar a exclusão de leituras impossíveis já corrigida na PR 99. |
| 07 · Ligação | Em [700 × 480](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/main-claro-min.png), aparece a silhueta vazia antes de qualquer instrução. `Views/HomeView.xaml.cs:38–51` empilha a figura primeiro abaixo de 880. `MainWindow.Redesign.cs:426–440` memoriza a tentativa pelo ID antes de saber o resultado. Falhar ou cancelar não limpa essa entrada. | Colocar a primeira instrução e a recuperação antes da figura. Distinguir «A aguardar cabo», «Autorize no telemóvel», «A ler», «Leitura interrompida» e «Falta o componente Android». Dar «Tentar novamente» e «Repetir diagnóstico» acessíveis na nova interface. Testar cancelar e retomar com o mesmo ID, sem reiniciar a aplicação. |
| 08 · Pedido | «Criar ficha» chama `Send_Click` em `MainWindow.Redesign.cs:58`. A [janela](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/envio-mismatch-claro.png) pede código e motivo. `MainWindow.Cloud.cs:14–47` comunica sucesso, fila e falha por `Log`. O registo está oculto no Balcão em `Views/StateView.xaml.cs:139–142`. | Chamar «Enviar à loja». Mostrar destino, progresso, «Pedido enviado», «Em fila neste PC» ou «Envio falhou» junto da ação. Conservar o estado depois de mudar de separador. Garantir uma submissão por intenção, sem pedir novo envio enquanto estiver em fila. Corrigir «6 letras» para «6 caracteres» no exemplo 54424B e na validação. |
| 09 · Inspeção | Em `Views/ChecklistView.xaml.cs:51–69,370–395`, as marcas e notas só passam ao relatório ao guardar. As fotos entram logo em `PhotoPaths`. Os separadores em `MainWindow.Redesign.cs:49–54,239–264` permitem sair e voltar a carregar o relatório. | Reproduzir com uma marca, uma nota e uma foto, mudar para Resolver e regressar. Usar um rascunho único por relatório, com «Guardar», «Descartar» e «Continuar a editar». Descartar remove só a associação da foto ao rascunho. Anular «Marcar o resto como bom» de uma vez. |
| 10 · Números | Em Estado, um quadrado âmbar identifica uma zona. Em Resolver, o mesmo quadrado conta ações visíveis ou mostra sempre 1 no hardware (`Views/ResolverView.xaml.cs:122–145,182–197`). Na demonstração, os números coincidem por acaso. | Usar o identificador do problema nos dois ecrãs. Mostrar a contagem como texto separado. Ao mudar para Técnico, a zona 2 deve continuar a ser a zona 2, mesmo com mais ações disponíveis. |
| 11 · Ações duplicadas | Calor e armazenamento sugerem ambos fechar aplicações (`Presentation/ResolutionPlanner.cs:82–97`). A vista conta caixas marcadas, mas só elimina duplicados depois do clique em `Views/ResolverView.xaml.cs:274–289`. | Com ambos os problemas no Balcão, quatro caixas selecionadas originam três ações distintas. Criar uma seleção única por ação, mostrar a que problemas se aplica e usar o mesmo conjunto no botão, na confirmação e na execução. |
| 12 · Certeza técnica | Um aviso ou falha de toque, imagem, bordas ou inspeção visual pode originar «defeito físico» e recomendação de troca (`ResolutionPlanner.cs:115–125`, `L10n.cs:505–510`). O [Resolver](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/resolver-claro.png) deixa ainda «Aplicar» inativo sem explicar a razão no cenário capturado. | Dizer «O toque falhou nesta zona. Repita o teste antes de propor substituição». Identificar o que foi medido e o que é hipótese. Ao desativar uma ação mostrar a condição em falta, como Android autorizado ou fim da leitura. «Anotado para orçamento» tem de ficar visível com opção de remover. |
| 13 · Perfis | O [primeiro ecrã](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/firstrun-claro.png) promete adaptação. Em `MainWindow.Redesign.cs:131–135,375–416` e `Components/AppHeader.xaml.cs:62–71`, Particular perde o seletor rápido mas mantém a disponibilidade de «Mostrar ao cliente» com relatório. Estado continua a oferecer «Criar ficha». Trocar o perfil volta geralmente a Estado. | Aplicar a matriz de perfis acima. Validar o cenário de uso pessoal sem termos de balcão e a mudança Balcão → Técnico em Resolver sem perder seleção. Preservar o consentimento existente. |
| 14 · Continuidade | O seletor de aparelhos, «Repetir», a comparação e vários controlos de bancada vivem na árvore `LegacyShell` (`MainWindow.xaml:16–345`). A árvore nova começa na linha 354. «Hoje» é uma lista de textos num diálogo dimensionado pelo conteúdo em `MainWindow.Redesign.cs:519–576`. | Inventariar cada comando e garantir um caminho visível no perfil adequado antes de retirar a interface antiga. O seletor deve distinguir dois modelos iguais. «Sessões» deve permitir procurar e reabrir um relatório em leitura, com scroll e limite à área útil. Contar leituras e aparelhos separadamente. |

### P2 · Acabamento com impacto no uso diário

- **Primeiro arranque.** Em [janela pequena](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/firstrun-escuro-min.png) só se vê a primeira escolha completa. Usar três linhas curtas com ícones da mesma família, uma frase por perfil e «Continuar» fixo. No topo, repetir o mesmo símbolo da marca que no resto da aplicação.
- **Inspeção.** Em [modo compacto](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/checklist-zonas-claro-min.png), a grelha de quatro decisões quebra de linha e os desenhos continuam lado a lado. Usar uma zona por linha, com a decisão atual escrita. Expandir os quatro estados para a zona ativa. Manter as teclas B/D/N/A, as setas, o progresso e «Guardar» acessíveis. Na vista larga, manter a grelha para operadores rápidos.
- **Definições.** O cabeçalho diz «Definições» e a [janela](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/opcoes-claro.png) diz «Opções». Agrupar Perfil e idioma, Aparência, Loja e IA, Histórico e privacidade. Mover o endereço da Cloud para Avançado. Distinguir claramente «Código da loja» de «Código de emparelhamento». Manter visível a ação de guardar.
- **Bancada.** Na [sessão de potência](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/bench-escuro.png), substituir os traços e o gráfico vazio por uma instrução no espaço do gráfico até haver uma amostra. Aumentar a legibilidade das fases e usar um verbo por ação. No [consentimento técnico](https://github.com/braindeadpt/oficinaos-diag/blob/b1228fa787c041d5459301a3ae2c89ad3833a57c/tools/UiShots/baselines/tecnico-consentimento-claro.png), manter o aviso destacado e indicar pelo nome o perfil a que se regressa.
- **Cliente.** Dizer «Capacidade estimada da bateria» quando o valor é saúde, para evitar confusão com carga atual. Evitar atribuir aquecimento a uma aplicação sem evidência. Dar ao operador uma forma visível de encerrar a apresentação no segundo monitor e testar o que acontece ao trocar de cliente.
- **Coerência editorial.** Rever «scan», «checklist» e «receitas» nas superfícies de uso pessoal. Preferir «diagnóstico», «inspeção física» e «ações». O README ainda apresenta o antigo terminal e token direto. Alinhar a documentação técnica e, quando o comportamento mudar, a ajuda pública no site OficinaOS.

### O percurso continua no telemóvel

**15 · P1 · Teste interrompido entre dois ecrãs.** Em [MainWindow.TestBench.cs](../../src/OficinaDiag/MainWindow.TestBench.cs#L91), a falta de rede local produz uma mensagem de registo mas o ramo iPhone continua a apresentar o QR. O Android pode usar o túnel USB. Não bloquear o Android por uma condição exclusiva da rede. Em iPhone sem endereço alcançável, substituir o QR por «Ligue o PC e o iPhone à mesma rede» com nova verificação. Distinguir o QR para **fazer testes** do QR para **levar o relatório**.

A [página de teste](../../src/OficinaDiag.Core/Tests/wwwroot/device-test.html#L2) usa fundo preto, letra monoespaçada, zoom desativado no viewport e perguntas como «ouviste?» e «sentiste?». Preservar estímulos de cor, grelha de toque e medição em ecrã inteiro. Fora da medição, alinhar a tipografia e o tratamento com o PC, verificar a língua selecionada, permitir ampliação e oferecer «Repetir» e «Não consegui testar» sem confundir impossibilidade com falha.

No PC, manter um painel «Continue no telemóvel» com nome do aparelho, espera, ajuda e saída. No telemóvel, distinguir «A enviar» de «Recebido pelo PC». Aproveitar a confirmação de receção que já existe. Testar falha de ligação entre terminar a prova e receber a confirmação.

## Estrutura proposta

### Uma sessão com caminhos curtos

1. **Sem aparelho** — apresentar a ação necessária para o aparelho detetado. Se não há deteção, permitir escolher as instruções Android ou iPhone. Histórico disponível sem cabo.
2. **Com aparelho** — cabeçalho estável com modelo, estado USB, hora da leitura, seletor se houver vários e «Terminar sessão». Mostrar «Relatório guardado» sempre que a leitura não corresponde ao aparelho ativo.
3. **Diagnóstico** — pôr primeiro a falha mais relevante, depois a cobertura, a inspeção física e a ação recomendada. Ligar cada linha ao teste certo. Só mostrar marcadores para posições conhecidas ou zonas claramente identificadas como aproximadas.
4. **Intervenção** — manter evidência, passos selecionados e confirmação juntos. Depois de aplicar, oferecer «Repetir testes afetados». Se faltar prova, manter o resultado em aberto.
5. **Entrega** — comparação com entrada identificada, estado de validação, pré-visualização e escolha de documento. Registar a devolução e oferecer «Próximo aparelho». Fechar a vista do cliente e limpar dados da sessão visível ao terminar, conservando o histórico local.
6. **Preparar aparelho** — acesso independente à Coruja, com entrada direta para quem veio por esse motivo. Retirar a TV Bela indisponível do percurso de um telemóvel incompatível. Instalar software não é um passo obrigatório entre diagnóstico e entrega.

### Regra para escolher o próximo passo

| Condição por ordem de precedência | Mensagem principal de exemplo | Ação em destaque |
|---|---|---|
| O aparelho ativo difere do relatório | Está a ver um diagnóstico anterior | Ver aparelho ligado |
| Falta autorização | Autorize a ligação no telemóvel | Ver instruções |
| Operação em curso | A ler o Galaxy S21 | Cancelar, se for possível |
| Intervenção efetuada sem novo teste | Ainda falta confirmar o resultado | Repetir testes afetados |
| Falha que exige confirmação | O toque falhou no canto inferior direito | Repetir teste de toque |
| Só falta uma verificação possível | Falta verificar a gaveta do SIM | Verificar gaveta do SIM |
| Avaliação concluída | Testes concluídos | Guardar relatório ou Mostrar ao cliente, segundo o perfil |

A intervenção pendente tem precedência sobre verificações opcionais e sobre uma falha antiga do mesmo componente. Se o teste individual ainda não for suportado, o botão deve dizer «Abrir testes do telemóvel» e explicar a sequência. No código atual, `MainWindow.Redesign.cs:88–94` encaminha para a inspeção ou para o teste interativo genérico.

### Regras de composição a experimentar

- Na janela inicial de **960 × 640**, desenhar primeiro a área útil abaixo do cabeçalho. A identificação, a falha principal e o próximo passo devem caber antes do primeiro scroll. Incluir esta dimensão no CI entre o mínimo e a captura larga.
- Em **700 × 480**, substituir a figura inicial por um ícone pequeno, compactar as notas numa linha, mostrar a instrução antes do mapa e levar «Mais» para um menu com nomes claros. Conservar área de conteúdo suficiente com texto ampliado.
- Em **1280 × 800**, usar uma coluna de aparelho com cerca de 240 unidades WPF e uma coluna de trabalho flexível. O mapa e a lista devem realçar-se mutuamente por rato e teclado. Evitar repetir armazenamento e outros dados em ambos os lados.
- Usar uma escala curta de espaçamentos de 4, 8, 12, 16, 24 e 32 unidades WPF. Experimentar título de 28–32, subtítulo de 18, corpo de 14–16 e metadados de 12–13. Um botão principal sólido por decisão, secundários discretos, texto e ícone para severidade. Reservar verde para êxito comprovado.
- Priorizar resposta imediata no teclado. Foco visível distinto da seleção, reposição do foco ao fechar diálogos, nomes acessíveis e anúncio de estados assíncronos. Evitar animações nas tarefas repetidas da bancada. Verificar com Narrador, alto contraste e movimento reduzido.

### Como evoluir o código sem perder funcionalidades

Manter os modelos puros em `OficinaDiag.Core/Presentation`. Introduzir um estado de sessão com aparelho ativo, relatório aberto, leitura de referência, perfil, tarefa, rascunho e operação em curso. Separar as regras de decisão da visibilidade WPF. Hoje `ShowInstall`, `ShowResolver`, `ShowDelivery` e `UpdateRedesignReport` repetem a composição de vistas e `RefreshResults` pode mudar a navegação.

Extrair primeiro a decisão de entrega e a elegibilidade de ações por aparelho. Depois, ligar os comandos aos dois caminhos de interface enquanto coexistirem. Substituir progressivamente chamadas a manipuladores de botões antigos por operações com resultado visível e motivo de indisponibilidade. Manter o registo para diagnóstico técnico. Migrar os controlos de bancada, desempenho, espelho, aplicações, serviço, comparação e atualização com uma prova de acesso em cada caso. Remover a árvore antiga só depois de provar a equivalência, incluindo modos de serviço e janelas pequenas.

## Plano de execução

| Ordem | Entrega | Âmbito e dependência | Critério de saída |
|---|---|---|---|
| 1 | Veredictos fiáveis | Core + WPF · 01, 03, 06. Começar aqui. | Falha persistente, agravamento, sem anterior, teste omitido, dados privados e cobertura incompleta têm resultados distintos. Nenhum visto indevido. |
| 2 | Sessão e instalação | Core + WPF · 02, 05, 07. Reutiliza a identidade da sessão. | A → B, cancelar, reconectar, dois aparelhos iguais e falta de acesso à Coruja têm recuperação clara. Nenhuma escrita no alvo errado. |
| 3 | Cliente e envio | WPF + relatórios · 04, 08. Usa a comparação da etapa 1. | Ficheiro e QR correspondem à pré-visualização. Sem rede, o Balcão vê a fila. Pedido e entrega local ficam distintos. |
| 4 | Protótipo e validação | Design + balcão · 07, 13, 14. Pode começar em paralelo com 1. | Validar Início, Estado e Entrega nos três perfis, antes de aplicar o padrão às restantes vistas. |
| 5 | Navegação e trabalho de bancada | WPF + Core · 09–14. Após 2 e 4. | Uma mudança de perfil ou separador não perde trabalho. Contagem, seleção e execução coincidem. Cada ferramenta tem um percurso verificado. |
| 6 | Continuidade e acabamento | WPF + web móvel + documentação · 15 e P2. | Percurso completo Android e iPhone, temas, idiomas, escalas e teclado. Atualizar ajuda e rever capturas antes da publicação. |

### Validação que decide se a experiência melhorou

Repetir o mesmo guião na versão atual e no protótipo, alternando a ordem. Primeira ronda proposta com seis pessoas, duas por perfil. Usar dados fictícios. Registar primeira ação, hesitações, recuos, tempo, pedidos de ajuda e interpretação verbal do resultado. A amostra serve para encontrar problemas, sem pretender estimar percentagens de toda a população.

| Tarefa | Sinal de aprovação proposto |
|---|---|
| Identificar o aparelho, o problema e o próximo passo | Pelo menos 5 de 6 conseguem fazê-lo em 10 segundos sem ajuda |
| Interromper e retomar uma leitura, depois mudar de aparelho | Nenhuma associação incorreta. Recuperação sem fechar a aplicação |
| Guardar uma inspeção com defeito, nota e fotografia | Sem perdas silenciosas nem anexos inesperados depois de descartar |
| Explicar ao cliente uma falha persistente e uma leitura incompleta | Ninguém interpreta nenhuma delas como reparação confirmada |
| Enviar sem rede e explicar o que aconteceu | A pessoa identifica a fila local e sabe que a loja ainda não recebeu o pedido |
| Preparar a Coruja em simulação | Todos identificam o aparelho, a perda de dados e o ponto de saída antes de prosseguir |

**Regressão.** Acrescentar casos a `DeliveryPlannerTests`, `DGUXStateTests`, `ResolutionPlannerTests` e aos testes de relatórios. Cobrir comandos por teclado e estados de sessão no UiShots. Usar testes da página móvel para entrega, recusa e repetição. Fazer a verificação física em Android e iPhone, com e sem rede, mais dois monitores com escalas diferentes. Incluir temas claro e escuro, 100/125/150%, PT/EN/ES/FR e pseudoidioma expandido.

**Capturas.** Seguir [AGENTS.md](../../AGENTS.md). Abrir PR antes de esperar pelo CI. Usar apenas o material do Windows 2022 do CI. Para aprovar capturas novas, pedir execução manual na branch, abrir e rever cada imagem. Para substituir uma referência, confirmar primeiro a falha de comparação no job correto. Uma comparação verde não demonstra que o texto ou a decisão de produto estão corretos.

**Sequência de decisão.** A primeira alteração a rever deve mostrar lado a lado o mesmo aparelho com falha repetida, teste em falta e teste aprovado. A segunda deve provar que a troca de cabo não muda silenciosamente o alvo. Só então faz sentido afinar a estética de todas as vistas.
