# Mouse Hub

Compartilha o mouse e teclado de UMA máquina (host) com várias outras, em tempo real. Funciona com mouse/teclado
USB porque a captura é por software (hooks do Windows). Aplicativo único com interface própria.

## App (versão atual) — `src/MouseHub.App`
- .NET Framework 4.8 + WinForms desenhado à mão (tema escuro). Executável de ~85 KB, sem instalar nada no Windows 10/11.
- Tela inicial: **Iniciar sessão** (host) ou **Entrar em uma sessão** (cliente, por código).
- O host já é o servidor (sem relay externo): TCP 47901–47910 + descoberta por UDP 47900. O cliente acha o host só
  pelo código; "Avançado" permite informar o IP.
- **Mapa da mesa** (host): grade onde se arrasta cada máquina para sua posição real; as bordas vizinhas ligam as telas.
  O cliente vê o mesmo mapa com a própria máquina destacada e a posição dela ("X fica acima de você").
- **Layouts** salvos em `%AppData%\MouseHub\config.txt` (por nome da máquina). Ctrl+Alt+L troca de layout.
- Teclas no host: Ctrl+Alt+F1…F9 (ir direto à máquina N), ScrollLock (voltar).
- Cursor virtual por máquina (cada cliente informa a resolução), posições absolutas, sem aceleração do Windows.
- Bandeja do sistema: fechar a janela com sessão ativa mantém tudo rodando.
- Opções de teste: `--no-hooks` (host sem captura), `--dry-run` (cliente sem injetar), `--debug` (log em
  `%AppData%\MouseHub\mousehub.log`), `--multi`, `--start host|join --code X --ip Y --name N`, `--shot arquivo.png`.

Build: `dotnet build src/MouseHub.App -c Release` → `bin/Release/net48/MouseHub.exe` (+ `.config`).
Distribuição: pasta `dist/MouseHub` + `dist/LEIAME.txt`.

## Versão antiga (linha de comando)
`src/MouseHub.Agent` + `src/MouseHub.Relay` + `layouts.json` (.NET 7, relay WebSocket). Mantida só como referência.

## Limitações / próximos passos
- Só Windows e só rede local por enquanto (para internet: VPN/porta aberta, ou um relay). Sem criptografia/autenticação além do código.
- Firewall do Windows precisa permitir o app na rede (o botão "Liberar firewall" faz isso).
- Janelas de administrador e tela de bloqueio só aceitam entrada se o app rodar como administrador.
- Validado em loopback: telas, conexão por IP e por código, mapa, layouts. A captura/injeção reais e a troca por borda
  ainda não foram testadas em 3 máquinas físicas.

## Atualização automática
- O app consulta `https://github.com/<dono>/mouse-hub/releases/latest/download/version.json` (constante `Repo` em
  `src/MouseHub.App/Updater.cs`). Se há versão mais nova, baixa o `MouseHub.exe`, confere o SHA-256, e se troca sozinho
  (renomeia o .exe em uso para `.old`, coloca o novo e reabre). Na tela inicial isso é automático; com sessão ativa
  aparece o botão **Atualizar** no cabeçalho.
- Sem internet nada quebra: o app segue funcionando e tenta de novo quando a rede voltar (e a cada 4 h).
- Publicar: `git push` na branch `main` → `.github/workflows/release.yml` compila e cria a release `vX.Y.N`
  (N = número da execução; a base `X.Y` fica em `VERSION_BASE`). Só dispara quando algo em `src/MouseHub.App/` muda.
- Teste local sem GitHub: `MouseHub.exe --update-url file:///C:/pasta/version.json` (ou env `MOUSEHUB_UPDATE_URL`).
- O workflow mantém só a release mais nova + 2 anteriores e apaga o resto (com as tags), para não ocupar espaço no GitHub.
- Os computadores precisam estar na mesma versão quando o protocolo de rede mudar (`MH2` no handshake).

## Compartilhar texto e arquivos (opcional)
- Botão **Compartilhar** (principal e clientes). Desligado por padrão e por máquina (`share=1` no `config.txt`).
- Texto: "Enviar texto copiado" / "Trazer texto de lá"; no principal, `Ctrl+Alt+V` envia e `Ctrl+Alt+B` traz, da máquina controlada.
- Arquivos: botão ou arrastar e soltar. O receptor confirma cada um; salva em `Downloads\MouseHub`. Limite 200 MB, texto ~60 mil caracteres.
- Cliente → cliente passa pelo principal (ele carimba a origem). Quadros 8–15 do protocolo; os pedaços de arquivo se intercalam com o mouse.
- Sem criptografia (só rede local confiável). Testes: `MOUSEHUB_SHARE=1`, `MOUSEHUB_SHARE_SCRIPT`, `MOUSEHUB_AUTOACCEPT=1`, `MOUSEHUB_PORT` (só desenvolvimento).

## Áudio entre máquinas (opcional)
- Aba **Áudio** na janela Compartilhar. Tudo começa desligado a cada abertura do programa (só o dispositivo e o volume ficam salvos).
- Quem **envia** captura o que toca nas próprias caixas (WASAPI loopback), converte para PCM 16 bits / estéreo / 48 kHz e manda
  blocos de 20 ms (quadro 16) ao destino `AudioDst`; o host resolve a **saída principal** (uma só; a última a ligar assume, avisos pelo quadro 17).
- A **saída principal** mistura as fontes e toca no dispositivo escolhido (WasapiOut, ~80 ms). Atraso total ~0,1 s; blocos atrasados são descartados.
- NAudio.Core/Wasapi vão embutidos (gzip) no exe e carregados por `AssemblyResolve` (`Program.cs`), mantendo um arquivo só (~300 KB).
- Quem envia continua tocando nas próprias caixas; para ouvir só na saída principal, abaixar o volume dele.
- Testes: `MOUSEHUB_AUDIO_TONE=1` (tom em vez de captura) e comandos `asend|asink|astop` no `MOUSEHUB_SHARE_SCRIPT`.

## Espelhar janelas (opcional)

Aba **Janelas** em "Compartilhar". Não vira segundo monitor: mostra, numa janela flutuante (arrastável, redimensionável, por cima de tudo, com modo sem borda), uma **única janela** de outro computador. Só visualização.

- Desligado por padrão em cada máquina; quem mostra precisa ligar "Permitir que outros vejam janelas deste computador" (aparece aviso e o texto "Sendo espelhado agora").
- Quem vê escolhe a máquina, clica "Ver janelas", seleciona e abre. A captura usa `PrintWindow`, então funciona mesmo com a janela coberta; minimizada pausa.
- Quadros JPEG (até 1600 px, ~10 fps), só enviados quando a imagem muda; descartados se a rede atrasar.
- A conexão não é criptografada (só rede local). Em notebook corporativo, captura de tela pode ser vista como acesso remoto pela política da empresa.

### Controlar a janela espelhada

Na máquina que mostra a janela, a aba Janelas tem "Permitir também que controlem a janela (mouse e teclado)" (desligado por padrão, só liga com o espelhamento ligado). Quem vê ativa o controle no menu do botão direito da janela espelhada ou com **Ctrl+Shift+F9** (o mesmo atalho desliga). Cliques, rolagem e teclas viram entrada real na janela de lá, que é trazida para frente; o cursor real daquele computador se move. Alt+F4 não é repassado.
