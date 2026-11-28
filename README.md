# PS4 Revert

Aplicação desktop para Windows construída em **.NET 8 + WinForms + WebView2** para conduzir, de forma guiada e segura, o procedimento de gravação das memórias **NOR** e **Syscon** no PlayStation 4 utilizando a placa **Teensy++ 2.0** e o utilitário **WeeTools**.

![Interface principal do PS4 Revert](imagens/tela.png)

> ⚠️ **Aviso importante:** A escrita direta nas memórias **NOR** e **Syscon** envolve risco físico e lógico caso backups inválidos ou conexões incorretas sejam utilizados. Mantenha sempre cópias íntegras dos dumps originais do seu console e nunca compartilhe dumps pessoais publicamente.

---

## Principais Recursos

- **Fluxo guiado em 4 etapas:**
  1. **Etapa 1 — Teensy (NOR):** checklist de preparação física, monitoramento USB/HalfKay e gravação do firmware `SPIway` no Teensy++ 2.0.
  2. **Etapa 2 — WeeTools (NOR e Syscon) + Teensy (Syscon):** gravação da memória **NOR** (`32 MB` / `33.554.432 bytes`), preparação/gravação do firmware **Syscon** no Teensy (`PS4SysconFlasher`) e gravação da memória **Syscon** (`512 KB` / `524.288 bytes`) em duas subetapas (*Apagando blocos* e *Gravando blocos*), com conclusão independente da ordem entre NOR e Syscon.
  3. **Etapa 3 — Restauração do Console:** checklist de conferência física após a gravação das memórias.
  4. **Etapa 4 — Validação e Conclusão:** resumo final do procedimento e opção de iniciar um **Novo Procedimento**.
- **Monitoramento USB e Serial em tempo real:** detecção automática de dispositivos Teensy via SetupAPI (`VID_16C0`, `PID_0478` HalfKay e `PID_0483` USB Serial) e leitura de portas COM em `HARDWARE\DEVICEMAP\SERIALCOMM`, além de monitoramento contínuo do estado em standby.
- **Automação isolada por módulo:**
  - `PS4Revert.Modules.Teensy`: controla o `ps4-teensy-1.58.exe` via servidor TCP local (`127.0.0.1:3149`) e comandos Win32 (`WM_COMMAND`), filtrando alertas inofensivos de arquivo `.elf` no log verboso.
  - `PS4Revert.Modules.WeeTools`: interage com o console UTF-8 do `ps4-wee-tools-pro-1.0.5.exe` (`PYTHONUNBUFFERED=1`) por streaming assíncrono de caracteres e parser multilíngue (`en`, `pt`, `es`, `ru`) com barra de progresso contínua.
- **Interface Dark Pro sem cintilação:** painel moderno em WebView2 com atualização *in-place* do modal de progresso, esquemas visuais SVG/PNG, janela **Sobre** dedicada e histórico persistente em `%LocalAppData%\PS4Revert\logs\session-yyyyMMdd.log`.
- **Suíte automatizada:** **34 testes** cobrindo validação de arquivos, detecção de configurações, orquestração de fluxo e módulos Teensy/WeeTools.

---

## Arquitetura do Repositório

```text
PS4Revert.sln
├── src/
│   ├── PS4Revert.Core/               # Domínio, orquestrador, validações, settings e monitor USB
│   ├── PS4Revert.Modules.Teensy/     # Integração com Teensy Loader (TCP + Win32)
│   ├── PS4Revert.Modules.WeeTools/   # Integração com WeeTools CLI (streaming + parser)
│   └── PS4Revert.App/                # Host WinForms + WebView2 e frontend (wwwroot/)
├── tests/
│   └── PS4Revert.Tests/              # Testes automatizados xUnit (34 testes)
├── installer/
│   ├── PS4Revert.iss                 # Script Inno Setup (instalador x64 self-contained)
│   ├── build-installer.ps1           # Script de build + empacotamento Windows
│   └── assets/                       # Imagens BMP do assistente de instalação
└── imagens/                          # Assets visuais de referência do projeto
```

---

## Pré-requisitos

### Para uso (Windows x64)
- Windows 10 ou Windows 11 (64 bits);
- Microsoft Edge WebView2 Runtime (geralmente já presente no Windows);
- Ou utilize o instalador pronto **`PS4Revert-Setup-1.0.0.exe`** disponível na seção **Releases** do repositório (já empacotado como aplicação *.NET self-contained*).

### Para compilação a partir do código-fonte
- [.NET 8.0 SDK (Windows)](https://dotnet.microsoft.com/download/dotnet/8.0);
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) *(opcional, apenas para gerar o instalador `.exe`)*;
- Node.js *(opcional, para validar sintaxe JavaScript com `node --check`)*.

---

## Ferramentas Externas e Dumps (Não Versionados)

Por segurança e por se tratarem de binários de terceiros e backups pessoais de console, estes arquivos ficam listados no `.gitignore` e **não** fazem parte do código-fonte no GitHub:

- `ps4-wee-tools-pro-1.0.5.exe` (na raiz ou em `tools\weetools\` / `weetools\`)
- `teensy\ps4-teensy-1.58.exe` (ou em `tools\teensy\`)
- `teensy\spiway_v0.60_teensy2.0.hex`
- `teensy\PS4SysconFlasher_Teensy++_2.0_v2.02.hex`
- `dumps\*.bin` contendo seus backups devidamente validados:
  - **NOR:** exatamente `33.554.432 bytes` (`32 MB`)
  - **Syscon:** exatamente `524.288 bytes` (`512 KB`)

Ao iniciar, o `SettingsService` detecta automaticamente os diretórios padrão e persiste as preferências do usuário em `%LocalAppData%\PS4Revert\settings.json`, permitindo também selecionar e validar caminhos manualmente na interface.

---

## Como Compilar, Testar e Empacotar

### 1. Restaurar e compilar a solução

```powershell
dotnet restore PS4Revert.sln
dotnet build PS4Revert.sln -c Debug
```

### 2. Executar a suíte de testes

```powershell
dotnet test tests/PS4Revert.Tests/PS4Revert.Tests.csproj -c Debug --no-build -v normal
```

### 3. Executar em modo de desenvolvimento

```powershell
dotnet run --project src/PS4Revert.App/PS4Revert.App.csproj
```

### 4. Gerar o instalador Windows (`dist\PS4Revert-Setup-1.0.0.exe`)

Com o **Inno Setup 6** instalado e as ferramentas externas posicionadas localmente:

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1
```

---

## Créditos e Referências

- **Autor:** Ilício Júnior — [GitHub (@Ilicio)](https://github.com/Ilicio) · [YouTube (@iliciojr)](https://www.youtube.com/@iliciojr)
- **Ecossistema integrado:**
  - **WeeTools** (`ps4-wee-tools-pro-1.0.5.exe`) — SPIway by Judges & SCTool by Abkarino & EgyCnq
  - **Teensy Loader / Firmwares** (`ps4-teensy-1.58.exe`, `SPIway`, `PS4SysconFlasher`)
