# Avalon Mouse

Aplicativo Avalonia para configurar mouses Attack Shark no macOS. O app localiza
o dispositivo por IOKit e permite ler e gravar configurações compatíveis do
mouse.

<img width="1504" height="954" alt="Captura de Tela 2026-12-06 às 16 25 46" src="https://github.com/user-attachments/assets/37cb8e3d-8526-4110-8d46-bffce2a6ec95" />
<img width="1509" height="952" alt="Captura de Tela 2026-12-06 às 16 25 58" src="https://github.com/user-attachments/assets/6d116362-a7f0-42f3-bde7-417fd3557cc2" />
<img width="1515" height="956" alt="Captura de Tela 2026-12-06 às 16 26 04" src="https://github.com/user-attachments/assets/3ab84099-d523-44e1-a7cd-73338df9bf76" />






## Recursos

- **DPI:** a tela lê e grava o relatório `0x04`. Ajuste seis níveis entre 100 e
  20000; os valores são ajustados aos passos aceitos pelo sensor. Escolha uma
  cor por HSV ou hexadecimal e use **Aplicar os 6 níveis** para gravar e
  verificar DPI e cores. Clique em um cartão para ativar o nível; a seleção
  acompanha os eventos enviados pelo mouse.
- **Remapeamento de tecla:** a tela lê e grava o relatório `0x08`. Configure os
  sete botões disponíveis: clique esquerdo, clique direito, clique do meio,
  avançar, voltar, DPI+ e DPI-. As funções incluem cliques, avançar/voltar,
  clique duplo, rolagem, mira e controles de DPI. O app carrega as funções
  existentes e confirma as gravações.
- **Bateria:** no modo 2.4G, o indicador é atualizado pelos eventos de status
  do mouse. Pode mostrar `--%` até receber uma leitura; valores enviados na
  escala de 0 a 10 são convertidos para porcentagem. A primeira leitura é
  estabilizada por 2,5 segundos para evitar valores iniciais desatualizados.

## Status das abas

| Aba                   | Status                          |
| --------------------- | ------------------------------- |
| DPI                   | Disponível                      |
| Remapeamento de tecla | Disponível                      |
| Desempenho            | Em desenvolvimento; tela visual |
| Parâmetros            | Em desenvolvimento; tela visual |
| Configuração          | Em desenvolvimento; tela visual |

Na tela de remapeamento, o slot 4 (ciclo de DPI) não é exibido porque este mouse
tem botões DPI+ e DPI-. O slot 5 é bloqueado pela ferramenta do fabricante; o
app tenta gravá-lo ao aplicar uma função e informa se o firmware recusar.

## Requisitos

- macOS 12.1 ou superior para executar a versão publicada.
- Permissão de privacidade do macOS para acesso HID, concedida ao aplicativo
  que iniciou o Avalon Mouse.
- SDK .NET 10 para executar ou publicar a partir do código-fonte.

## Executar em desenvolvimento

O projeto usa o SDK .NET 10, selecionado pelo `global.json`:

```sh
dotnet --version
dotnet run --project "AvalonMouse.csproj"
```

## Publicar para macOS Intel

Com o SDK .NET 10 instalado, gere a publicação autocontida para Macs Intel
(x64):

```sh
dotnet publish "AvalonMouse.csproj" -p:PublishProfile=Properties/PublishProfiles/macOS-Intel.pubxml
```

O comando gera o executável `AvalonMouse` e o pacote `AvalonMouse.app` em
`bin/Publish/osx-x64/`. O pacote usa `src/resources/mouse.icns` como ícone e
pode ser aberto pelo Finder. O bundle recebe uma assinatura ad-hoc para manter
sua integridade; a publicação inclui o runtime do .NET e as bibliotecas nativas,
portanto o computador de destino não precisa instalar o .NET. As bibliotecas
nativas são extraídas ao iniciar o aplicativo.

A assinatura ad-hoc não identifica um desenvolvedor e não substitui uma
assinatura Developer ID nem a notarização. O Gatekeeper ainda pode exigir que o
usuário autorize a abertura. Para distribuir, compacte o `AvalonMouse.app` em
um ZIP e envie esse ZIP à release; não envie os arquivos internos separadamente.
No macOS, gere o arquivo com:

```sh
ditto -c -k --sequesterRsrc --keepParent \
  "bin/Publish/osx-x64/AvalonMouse.app" \
  "AvalonMouse-macos-intel.zip"
```
