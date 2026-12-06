# Avalon Mouse

Aplicativo Avalonia inspirado nas referências visuais do ATKsoft. No macOS, a
tela inicial localiza interfaces de configuração Attack Shark por IOKit. A tela
de DPI lê e grava o relatório 0x04. A tela de remapeamento lê e grava o
relatório 0x08; as demais telas ainda são visuais.

Na tela de DPI, arraste o controle ou digite um valor entre 100 e 20000. Os
valores são ajustados aos passos aceitos pelo sensor. Clique no seletor de cor
ao lado de cada nível para escolher uma cor por HSV ou hexadecimal; **Aplicar
os 6 níveis** grava DPI e cores no mouse e verifica os dados gravados. Clique em
um cartão para ativar aquele nível; a seleção acompanha os eventos enviados
pelo mouse.

Na tela **Remapeamento de tecla**, aparecem somente os sete botões do mouse:
clique esquerdo, clique direito, clique do meio, avançar, voltar, DPI+ e DPI-.
Selecione um botão, escolha uma função (cliques, avançar/voltar, clique duplo,
rolagem, mira ou funções de DPI) e pressione **Aplicar**. A tela carrega as
funções existentes e confirma a gravação no mouse. O slot 4, correspondente ao
ciclo de DPI, não é exibido porque este mouse tem botões DPI+ e DPI-. O slot 5
é bloqueado pela ferramenta do fabricante; o app tenta gravá-lo somente quando
você aplica uma função e mostra o erro se o firmware recusar.

No modo 2.4G, o indicador de bateria é atualizado pelos eventos de status do
mouse; pode mostrar `--%` até o mouse enviar uma leitura, por exemplo ao ser
movido para sair do repouso. A primeira leitura é estabilizada por 2,5 segundos
para evitar exibir o valor inicial desatualizado enviado por alguns firmwares.
Leituras enviadas em escala de 0 a 10 são convertidas para porcentagem.

O acesso HID depende das permissões de privacidade do macOS para o aplicativo
que iniciou o Avalon Mouse.

## Executar

O projeto usa o SDK .NET 10, selecionado pelo `global.json`:

```sh
dotnet --version
dotnet run --project "AvalonMouse.csproj"
```

## Publicar para macOS Intel

Com o SDK .NET 10 instalado, gere um executável autocontido para Macs Intel
(x64) usando o perfil de publicação:

```sh
dotnet publish "AvalonMouse.csproj" -p:PublishProfile=Properties/PublishProfiles/macOS-Intel.pubxml
```

O executável `AvalonMouse` será gerado em
`bin/Publish/osx-x64/`. A publicação inclui o runtime do .NET e as bibliotecas
nativas, então o computador de destino não precisa instalar o .NET. As
bibliotecas nativas são extraídas ao iniciar o executável.

Para executar, use macOS 14 ou superior. A distribuição não é assinada nem
notarizada; o Gatekeeper pode exigir que o usuário autorize a abertura.
