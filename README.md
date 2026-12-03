# Ar-condicionado LG na bandeja do Windows

Um app pequeno para controlar os ares-condicionados LG (ThinQ) pela bandeja do Windows: ligar, desligar, temperatura, modo, vento, aleta, luz do visor, desligar sozinho e cenas. Usa a **API oficial LG ThinQ Connect** com o seu token pessoal.

- **Clique no ícone:** abre o painel ao lado do relógio, com um cartão por aparelho.
- **Botão direito:** menu rápido. Ligar e desligar cada aparelho, cenas, temperatura, ligar ou desligar todos.
- **Atalhos de teclado globais**, configuráveis. Por padrão: `Ctrl+Alt+A` abre o painel e `Ctrl+Alt+Shift+A` desliga todos.
- **O ícone mostra o estado:**
  - círculo azul: algum ar ligado;
  - só o floco: todos desligados;
  - ponto âmbar: falta o token, sem rede ou aparelho com falha.
- **A dica do ícone** (passar o mouse por cima) mostra cada aparelho, a temperatura e o ambiente.

C# / WPF, .NET 10, sem pacotes de terceiros no app (só o xUnit nos testes).

## Requisitos

- Windows 10 ou 11.
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) para o `.exe` pequeno. O `.exe` autocontido não precisa dele.
- Para compilar: .NET 10 SDK. Visual Studio 2026 ou `dotnet` na linha de comando.
- Os aparelhos cadastrados no app LG ThinQ, com o controle remoto ligado.

## Primeiro uso

1. Entre em <https://connect-pat.lgthinq.com> com a mesma conta LG do app ThinQ.
2. Crie um token (PAT). Marque as permissões de listar os aparelhos, ver o estado e controlar.
3. Abra o app. Sem token, ele abre direto nas configurações. Cole o token e clique em **Testar e salvar**. O app testa o token com a LG antes de salvar e mostra os ares que achou.

O token fica no **Gerenciador de Credenciais do Windows**, com o nome `LgAcTray:lg-thinq-token`, nunca em arquivo.

A região padrão é **Américas (AIC)** e o país **BR**. Para uma conta de outro país, mude em Configurações → Região da conta.

### Experimentar sem token

```
LgAcTray.exe --demo
```

Abre o painel com dois aparelhos inventados (uma API de mentira dentro do próprio app, em `ThinQ/DemoApi.cs`). Nada sai da máquina e nenhum ar de verdade é tocado. Dá para rodar ao lado do app normal.

## Compilar, testar e gerar o executável

```powershell
dotnet build                     # compila a solução (LgAcTray.slnx)
dotnet test                      # 55 testes, sem rede e sem aparelho
.\scripts\publicar.ps1           # dist\LgAcTray.exe (~0,3 MB, usa o .NET instalado)
.\scripts\publicar.ps1 -Autocontido   # dist\LgAcTray.exe (~70 MB, roda sem o .NET)
```

No Visual Studio, abra `LgAcTray.slnx`. Para rodar em modo demonstração, coloque `--demo` nos argumentos de linha de comando do projeto.

Para iniciar com o Windows: menu do ícone → **Iniciar com o Windows**. O app grava uma entrada em `HKCU\...\Run` apontando para o `.exe` de onde ele está rodando. Por isso, ponha o `.exe` numa pasta fixa antes de ligar essa opção, por exemplo `%LOCALAPPDATA%\Programs\LgAcTray`.

### Antivírus (Kaspersky)

Com o ícone embutido no `.exe`, o Kaspersky marcou o executável como `VHO:Trojan.Win32.Sdum.gen`. Essa é uma detecção heurística na nuvem, comum em executáveis novos e sem assinatura digital. Sem o ícone embutido, ele não reclamou.

Por isso o ícone fica fora do `.exe` por padrão. O ícone da bandeja é desenhado em código e não muda. Se quiser o ícone no Explorer, use `.\scripts\publicar.ps1 -EmbutirIcone` e adicione uma exclusão no antivírus. A solução definitiva seria assinar o executável.

## Estrutura

```
src/LgAcTray/
  ThinQ/Ar.cs              a lógica pura: estado, comandos, etapas, cenas, frases (sem rede)
  ThinQ/ThinQClient.cs     o cliente HTTP da API ThinQ Connect
  ThinQ/DemoApi.cs         a API de mentira do --demo
  Services/AcService.cs    o estado dos aparelhos; executa as ações do painel, do menu e dos atalhos
  Services/HotKeys.cs      atalhos globais (RegisterHotKey)
  Services/CredentialStore.cs   o token no Gerenciador de Credenciais
  Services/AppConfig.cs    %APPDATA%\LgAcTray\config.json (atalhos, região, client id)
  Services/AutoStart.cs    iniciar com o Windows
  UI/PanelWindow.xaml(.cs) o painel perto da bandeja
  UI/UnitCard.cs           o cartão de cada aparelho
  UI/SettingsView.cs       as configurações
  UI/TrayIcon.cs           o ícone, a dica e o menu da bandeja
  UI/Theme.xaml            cores e estilos
tests/LgAcTray.Tests/      xUnit: a lógica e o cliente HTTP contra uma API falsa
```

## Como funciona a conversa com a LG

São três chamadas:
- `GET /devices` lista os aparelhos;
- `GET /devices/{id}/state` lê o estado;
- `POST /devices/{id}/control` manda o comando.

Os cabeçalhos são o token (`Bearer`), `x-country`, `x-client-id` (um por instalação, guardado no `config.json`), `x-message-id` (um por chamada), `x-api-key` (a chave pública do SDK oficial da LG) e `x-service-phase: OP`.

O que o código já trata, conforme o projeto de origem:
- **Um apito só:** várias mudanças vão num corpo só, porque o aparelho apita a cada comando. Se o aparelho recusar o conjunto, elas vão uma por uma.
- **Ligar quem já está ligado** (ou desligar quem já está desligado) faz a LG recusar o comando inteiro (erro 2302). O app lê o estado antes e tira essa parte.
- **Trocar de modo** faz o aparelho voltar à temperatura e ao vento guardados daquele modo. O modo vai primeiro, sozinho; depois de uma pausa de 2,5 s vai a temperatura, e o vento vai numa etapa própria.
- **Erros 2208 e 2209** (aparelho ocupado) são repetidos depois de 1,5 s e 3 s.

Esses comportamentos vieram do projeto de origem e foram testados pelo autor dele, nos aparelhos dele (modelo RAC_0B0001_WW). **Ainda não foram testados nos seus aparelhos.** Os testes deste repositório só conferem a lógica, contra uma API falsa.

Na primeira vez com o seu token, vale testar comando por comando: ligar, temperatura, modo, vento, aleta, luz, desligar sozinho, cenas e desligar. Acompanhe pelo log. Se algo não pegar, o log mostra o que foi mandado e o erro da LG.

## Arquivos e privacidade

- `%APPDATA%\LgAcTray\config.json`: atalhos, região, aparelho em foco e client id. Nada secreto.
- `%APPDATA%\LgAcTray\log.txt`: o que foi mandado a cada aparelho e os erros. Nunca contém o token. Fica limitado a ~256 KB.
- O app só fala com a API da LG (`api-*.lgthinq.com`). Sem telemetria.

Memória medida neste PC: com o painel aberto, ~150 MB de working set; escondido, na bandeja, ~10–15 MB (o app devolve a memória da tela ao esconder o painel). CPU parada entre as leituras, que acontecem a cada 2 minutos.

## Créditos

A lógica de `ThinQ/Ar.cs` e `ThinQ/ThinQClient.cs` e o desenho da tela foram portados para C# a partir do módulo de ar-condicionado do Orion Notch, um fork do Coucou, de Louis Raillé (licença MIT, © 2026 Louis Raillé). O módulo original, por sua vez, aprendeu o comportamento da API com o lg-ac-desktop, de gabrielcs-aero (MIT).

A chave pública `x-api-key` é a do SDK oficial da LG (pythinqconnect). Ela é a mesma para todos os clientes e não é segredo.
