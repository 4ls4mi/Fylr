# Primeiros passos com o Fylr

[Todos os idiomas](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [Fylr no GitHub](https://github.com/4ls4mi/Fylr)

## Instalar e atualizar

Baixe e execute `Fylr-0.3.79-x64-setup.exe` no Windows x64. Se o PC não tiver o .NET 10 Desktop Runtime, o instalador o instala sozinho; aprove o aviso do Windows. Abra o Fylr no menu Iniciar ou selecione **Open Fylr** no fim da instalação. No Fylr, acesse **Main menu → Updates → Check for updates**. Nessa tela, você pode baixar e instalar atualizações ou ativar a atualização automática.

## Navegar e personalizar

- O Fylr abre em **This PC** por padrão. Clique em **Devices and drives** para recolher ou expandir a lista de unidades. Em **Home** você encontra **Quick access**, **Favourites & shared** e a atividade recente. Para abrir o Fylr em Home, procure **Open Fylr to** em **Settings → Navigation → Tabs and workspaces**.
- O menu da barra lateral oferece **Full**, **Icons only** e **Hidden**. No modo Full, arraste o divisor para ajustar a largura. Se ocultar a barra lateral, use **Show navigation panel** ao lado do botão Voltar para restaurá-la. Expanda **Windows** na parte inferior da barra para acessar as ferramentas do sistema.
- Clique em um trecho do caminho para ir até o local correspondente. A seta ao lado mostra as pastas e os arquivos compactados que estão diretamente ali. Clique em um espaço vazio na barra de endereços para ver os caminhos recentes ou pressione **Ctrl+L** para editar o caminho. Use **View** para escolher o tamanho dos ícones ou mudar para **List**, **Details**, **Tiles** ou **Content**.
- Use **Ctrl+T** para abrir uma guia, **Ctrl+K** para buscar, **Alt+↑** para subir um nível e **Ctrl+A** para selecionar tudo. Use **Ctrl+clique** para incluir ou retirar itens individuais e **Shift+clique** para selecionar um intervalo. Arraste a partir de uma área vazia para selecionar os itens de um retângulo.

Para restaurar o visual original, escolha **Fylr default** em **Settings → Appearance → Whole-app design**.

## Ocultar ou proteger itens

- Clique com o botão direito em um item e selecione **Hide**. **View → Show → Hidden items** mostra itens ocultos comuns em tom mais apagado. Clique com o botão direito e selecione **Unhide** para retirar o atributo Oculto. O conteúdo continua legível.
- Use **Lock with password…** para criptografar um arquivo ou uma pasta no caminho atual. Ao abri-lo no Fylr, informe a senha para restaurar o item. Bloqueie o item novamente após usar. **Protect copy with password…** cria um arquivo criptografado `.fylrlock` separado e mantém o original legível.
- Em um executável ou atalho compatível, **Require password to launch in Fylr…** faz com que o Fylr peça uma senha ao iniciar o aplicativo. Iniciar o aplicativo diretamente pelo Windows pode contornar essa solicitação.

## Propriedades, Lixeira e Painel de Controle

Selecione um item e pressione **Alt+Enter** ou escolha **Properties** no menu de contexto. Guias como **Details**, **Security**, **Sharing** e **Shortcut** aparecem conforme o tipo de item. Em **Recycle Bin**, use **View** para mudar a visualização ou escolher **Item icons**. Selecione itens arrastando, com Ctrl ou Shift ou pressionando **Ctrl+A**. **Delete permanently…** e **Empty Recycle Bin** pedem confirmação. Abra **Control Panel** no grupo **Windows** da barra lateral. As ferramentas compatíveis usam o tema do Fylr. Outras ferramentas podem abrir no Windows.

## Integração com o Windows e seletor de arquivos

Em **Settings → Integrations → Windows replacement**, ative **Use Fylr for Windows replacements**. Isso redireciona para o Fylr os acessos compatíveis a pastas e unidades, **Win+E** e o Gerenciador de Tarefas. O Windows pode pedir aprovação de administrador. Desative a opção para restaurar esses acessos. Se a configuração estiver incompleta, reative a opção para tentar novamente ou escolha **Turn off and restore Windows**. **Open Fylr in Windows Default apps** serve para associar arquivos ZIP e bibliotecas do Windows.

Deixe o Fylr em execução para as janelas compatíveis de abrir, salvar e selecionar pasta. Reabra os aplicativos que já tinham carregado um seletor antes de ativar a integração. Você pode continuar navegando no Fylr enquanto o seletor está aberto. Ele tem sua própria barra lateral redimensionável e suas próprias opções de visualização. **Search this PC** pesquisa nas unidades indexadas. **Use Windows picker** devolve a solicitação ao seletor do Windows. Janelas personalizadas ou antigas podem continuar com sua interface própria.

## Gerenciador de Tarefas e limites por aplicativo

Abra **Task Manager** pela barra lateral ou pressione **Ctrl+Shift+Esc** com a integração ativada. Em **Processes**, arraste os divisores para ajustar as colunas. **Download** e **Upload** mostram as velocidades separadamente, e **TCP** mostra o número de conexões. A medição começa automaticamente quando é compatível. Se os dados não aparecerem após uma solicitação de permissão do Windows, use **Enable network rates** para tentar novamente. Em **App limits**, consulte ou remova limites. Clique com o botão direito em um processo para aplicar os limites disponíveis de CPU, memória e rede.
