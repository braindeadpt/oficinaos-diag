# Receita `coruja.android` — passos do dono

Esta receita é o contrato assinado que o Diag executa para instalar a Coruja.
A Cloud guarda e entrega o envelope, mas **não** tem a chave privada do
catálogo. A chave privada é só do dono e nunca entra no repositório, no CI,
em capturas ou em relatórios.

## O que a receita faz

1. Lê pré-verificações do aparelho (SDK, contas visíveis e device owner).
2. Instala o APK `coruja-apk` descarregado por token da reserva, depois de
   o Diag verificar SHA-256 do ficheiro e SHA-256 do certificado de assinatura.
3. Ativa `dpm set-device-owner` — este é o **ponto sem retorno**. Abortar
   antes dele não consome crédito/vale; depois dele o Diag já não reverte
   automaticamente.
4. Atribui e verifica os papéis `HOME`, `DIALER`, `CALL_SCREENING` e
   `BROWSER`, aplica permissões, navegação de 3 botões, definições de ecrã,
   animações, rádios do modo de avião, hora e notificações ruidosas.
   Nota de plataforma: o serviço `role` só existe a partir do Android 10
   (API 29). Em Android 9 (API 28) os papéis não são aplicáveis — a Coruja,
   já device owner, regista-se a si mesma como ecrã de início com
   `addPersistentPreferredActivity` — e a receita trata-os como verificados
   sem serviço em vez de falhar a instalação.
5. Importa opcionalmente a configuração gerada por `prepare_phone_config`.
6. Simula a limpeza e pede confirmação explícita com a lista de pacotes. A
   proteção ganha sempre; as regras vêm do CR-3. Se o device owner foi criado
   nesta mesma execução, as cópias da lista instaladas pelo utilizador também
   saem sem `-k`, porque nesse telemóvel novo não são dados do cliente.
7. Arranca a Coruja, confirma `SEND_SMS` e liga opcionalmente a nuvem da
   família.
8. No fim, o ecrã «Experimente agora» recolhe as quatro provas e o resultado
   agregado/anónimo vai no campo `compat` do `complete`.

## Preparar uma versão nova

1. Edite `recipes/coruja.android.json`. Não invente ações: cada `action` tem
   de existir no catálogo tipado do Diag e cada parâmetro passa na validação.
2. Suba `version` sempre que o conteúdo mudar. Receitas já publicadas são
   imutáveis na Cloud.
3. Confirme que as chaves `coruja.*` usadas no manifesto existem em pt/en/es/fr.
   Os testes do Diag reprovam qualquer texto em falta.
4. Valide localmente com os testes:

   ```powershell
   dotnet test tests/OficinaDiag.Tests/OficinaDiag.Tests.csproj --filter FullyQualifiedName~CorujaInstallTests
   ```

## Assinar a receita

Pré-requisito único: a chave privada do catálogo já existe fora do
repositório. A criação/renovação é com `tools/generate-catalog-key.ps1`;
a pasta `C:\Users\Braindead\chaves-release` é intocável para agentes e esta
chave não é a chave de release do Diag.

Execute na máquina do dono, com a PEM fora do checkout:

```powershell
dotnet run --project tools/SignRecipe/SignRecipe.csproj -- `
  recipes/coruja.android.json `
  --key C:\caminho\fora\do\repo\catalogo.pem `
  --out out\coruja-envelope.json `
  --print-public
```

O comando recusa uma PEM dentro do repositório, valida o manifesto antes de
assinar e escreve `{ keyId, manifest, sig }`. A assinatura é ECDSA
P-256/SHA-256/P1363 sobre os bytes UTF-8 exatos do manifesto. A linha
`sign-recipe: public=...` é a chave pública a embutir no Diag quando a chave
roda; não é segredo.

## Publicar na Cloud

Copie `out/coruja-envelope.json` e o APK de release para o diretório de
artefactos da Cloud. Depois, no host/contentor da Cloud:

```bash
docker compose exec web bun run installs recipe upload coruja /srv/cloud/artifacts/coruja-envelope.json
docker compose exec web bun run installs artifact add coruja <versao> coruja-apk.apk --cert-sha256 <64-hex-do-certificado>
```

A Cloud valida a forma/coerência do envelope, mas não verifica a assinatura —
essa verificação é fechada no Diag. O `claim` falha com `product_unavailable`
enquanto não existirem artefactos da versão atual.

## Proibições operacionais

- Não use chaves efémeras de teste em produção nem chaves reais em testes.
- Não coloque serial, IMEI, token da loja, vale ou chave da família no
  manifesto, em docs, em capturas ou no payload `compat`.
- Não altere a lista de limpeza sem rever o CR-3 e a proteção dinâmica no
  telemóvel de teste.
- Não publique uma versão sem provar a descarga/instalação num emulador e,
  antes da primeira entrega a cliente, num telemóvel de teste real.
