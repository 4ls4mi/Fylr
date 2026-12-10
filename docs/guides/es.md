# Primeros pasos con Fylr

[Todos los idiomas](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [Fylr en GitHub](https://github.com/4ls4mi/Fylr)

## Instalar y actualizar

Descarga y ejecuta `Fylr-0.3.79-x64-setup.exe` en Windows x64. Si el equipo no tiene .NET 10 Desktop Runtime, el instalador lo instala por sí mismo; acepta el aviso de Windows. Abre Fylr desde Inicio o elige **Open Fylr** al terminar. En Fylr, ve a **Main menu → Updates → Check for updates**. Desde ahí puedes descargar e instalar actualizaciones o activar la actualización automática.

## Explorar y personalizar

- **This PC** es la página inicial. Pulsa **Devices and drives** para plegar o desplegar las unidades. En **Home** tienes **Quick access**, **Favourites & shared** y la actividad reciente. Para empezar en Home, busca **Open Fylr to** en **Settings → Navigation → Tabs and workspaces**.
- El menú de la barra lateral ofrece **Full**, **Icons only** y **Hidden**. En el modo Full, arrastra el separador para ajustar el ancho. Si la ocultas, pulsa **Show navigation panel** junto al botón Atrás para recuperarla. Despliega **Windows** al final de la barra para ver las herramientas del sistema.
- Pulsa un tramo de la ruta para ir a esa ubicación. La flecha de cada tramo muestra las carpetas y los archivos comprimidos que contiene directamente. Pulsa una zona vacía de la barra de direcciones para ver rutas recientes o **Ctrl+L** para editar la ruta. En **View** puedes cambiar el tamaño de los iconos o elegir **List**, **Details**, **Tiles** y **Content**.
- Usa **Ctrl+T** para abrir una pestaña, **Ctrl+K** para buscar, **Alt+↑** para subir a la carpeta anterior en la jerarquía y **Ctrl+A** para seleccionar todo. Con **Ctrl+clic** añades o quitas elementos y con **Mayús+clic** seleccionas un intervalo. Arrastra desde un espacio vacío para seleccionar un área.

Para recuperar el diseño de fábrica, elige **Fylr default** en **Settings → Appearance → Whole-app design**.

## Ocultar o proteger elementos

- Haz clic derecho en un elemento y elige **Hide**. **View → Show → Hidden items** muestra los elementos ocultos normales con menos opacidad. Elige **Unhide** en el menú contextual para quitar el atributo de oculto. Los datos siguen siendo legibles.
- Elige **Lock with password…** para cifrar un archivo o carpeta en su ubicación actual. Al abrirlo desde Fylr, se te pide la contraseña y se restaura el elemento. Vuelve a bloquearlo al terminar. **Protect copy with password…** crea un archivo cifrado `.fylrlock` por separado y deja el original legible.
- Si eliges **Require password to launch in Fylr…** en un ejecutable o acceso directo compatible, Fylr te pide una contraseña antes de abrir la aplicación. Abrirla directamente desde Windows permite omitir ese aviso.

## Propiedades, papelera y Panel de control

Selecciona un elemento y pulsa **Alt+Intro** o elige **Properties** en su menú contextual. Las pestañas **Details**, **Security**, **Sharing** y **Shortcut** aparecen según el tipo de elemento. En **Recycle Bin**, usa **View** para cambiar la presentación o elegir **Item icons**. Puedes seleccionar arrastrando, con Ctrl o Mayús, o con **Ctrl+A**. **Delete permanently…** y **Empty Recycle Bin** piden confirmación. Abre **Control Panel** desde el grupo **Windows** de la barra lateral. Fylr muestra las herramientas compatibles con su propio tema y puede abrir el resto desde Windows.

## Integración con Windows y selector de archivos

En **Settings → Integrations → Windows replacement**, activa **Use Fylr for Windows replacements**. Esto redirige a Fylr los accesos compatibles a carpetas y unidades, **Win+E** y el Administrador de tareas. Windows puede pedir permiso de administrador. Desactiva el interruptor para restaurar esos accesos. Si la configuración quedó incompleta, actívalo para reintentar o elige **Turn off and restore Windows**. **Open Fylr in Windows Default apps** sirve para asociar archivos ZIP y bibliotecas de Windows.

Mantén Fylr en ejecución para los cuadros compatibles de apertura, guardado y selección de carpetas. Reinicia las aplicaciones que ya habían cargado un selector antes de activar la integración. Puedes seguir explorando Fylr con el selector abierto. El selector tiene su propia barra lateral ajustable y sus propios ajustes de vista. **Search this PC** busca en las unidades indexadas. Con **Use Windows picker** puedes devolver la solicitud al selector de Windows. Los cuadros personalizados o antiguos pueden seguir usando su propia interfaz.

## Administrador de tareas y límites por aplicación

Abre **Task Manager** desde la barra lateral o pulsa **Ctrl+Mayús+Esc** con la integración activada. En **Processes**, arrastra los separadores para ajustar el ancho de las columnas. **Download** y **Upload** muestran las velocidades por separado, mientras que **TCP** muestra el número de conexiones. La medición se inicia automáticamente cuando es compatible. Si no aparecen las velocidades tras una solicitud de permisos, vuelve a intentarlo con **Enable network rates**. Abre **App limits** para consultar o quitar límites. Haz clic derecho en un proceso para aplicar los límites de CPU, memoria y red disponibles.
