# BarraIOS

Un notch tipo **Isla Dinámica** y un **dock** al estilo iPhone/Mac para **Windows 11**.

Es un solo programa ligero escrito en C#, sin instaladores ni dependencias: se compila con el compilador que ya trae Windows.

## Capturas

| Notch en reposo | Notch abierto (Inicio) |
|---|---|
| ![Notch en reposo](capturas/notch-reposo.png) | ![Panel del notch, pestaña Inicio](capturas/notch-inicio.png) |

| Pestaña Control | Pestaña Trabajo |
|---|---|
| ![Pestaña Control](capturas/notch-control.png) | ![Pestaña Trabajo](capturas/notch-trabajo.png) |

**Dock**

![Dock con fondo transparente mate](capturas/dock.png)


---

## Índice

- [Capturas](#capturas)
- [Requisitos](#requisitos)
- [Instalación](#instalación)
- [El notch](#el-notch)
- [El dock](#el-dock)
- [Menú de clic derecho](#menú-de-clic-derecho)
- [Privacidad: qué hace con tu PC](#privacidad-qué-hace-con-tu-pc)
- [Desinstalar](#desinstalar)
- [Solución de problemas](#solución-de-problemas)
- [Archivos del proyecto](#archivos-del-proyecto)

---

## Requisitos

- **Windows 11** (recomendado) o Windows 10 versión 2004 o posterior.
- **.NET Framework 4.x**, que ya viene incluido en Windows. No hay que instalar nada.

## Instalación

1. Descarga el proyecto: en GitHub, botón verde **Code → Download ZIP**, y descomprímelo donde quieras (por ejemplo, en `Documentos\BarraIOS`).
2. Haz doble clic en **`COMPILAR.bat`**.
   - Usa el compilador de C# que trae Windows (`csc.exe`).
   - Si ya había una versión abierta, la cierra sola antes de compilar.
   - Al terminar, se crea `BarraIOS.exe` y se abre automáticamente.
3. Para que se abra al encender la PC: clic derecho en el notch → **Iniciar con Windows**.

> **Control inteligente de aplicaciones:** Windows 11 bloquea los programas que no tienen firma digital, y un `.exe` que compilas tú mismo nunca la tiene. Si te aparece el aviso "El control inteligente de aplicaciones bloqueó…", la única forma de usarlo es desactivar esa protección en **Seguridad de Windows → Control de aplicaciones y navegador → Configuración del Control inteligente de aplicaciones**. Tenlo en cuenta antes de hacerlo: es una capa de seguridad útil.

> **"Windows protegió su PC":** si aparece este otro aviso, elige **Más información → Ejecutar de todas formas**.

---

## El notch

Una isla pegada al borde de arriba de la pantalla, como el notch de una MacBook.

### En reposo
- **Hora**, **conexión** (wifi con la intensidad de la señal, cable o sin conexión) y **clima**.
- Si suena música: la portada, la canción y un **visualizador** que se mueve con el sonido real (Spotify, YouTube, Apple Music, navegadores…).
- Si el cronómetro de trabajo está corriendo, muestra el tiempo en verde.

### Al pasar el ratón
El notch se transforma con una animación fluida en un panel con tres pestañas.

**Inicio**
- **Música:** portada, canción, artista, barra de progreso y botones anterior / pausa / siguiente.
- **Volumen:** arrastra la barra; clic en el altavoz para silenciar.
  Clic derecho en el altavoz: *Solucionar problemas de sonido*, *Abrir mezclador de volumen* y *Configuración de sonido* (como en Windows).
- **Brillo:** en laptops, y en monitores compatibles con DDC/CI. Si tu monitor no lo permite, la fila no aparece.
- **Clima:** temperatura, estado, máxima y mínima (clic para actualizar).
- **Calendario** del mes.

**Control** (estilo Centro de control del iPhone)
- **Wi-Fi:** abre la lista de redes de Windows (si estás por cable, dice "Ethernet").
- **Bluetooth:** abre sus ajustes.
- **Modo oscuro:** activa o desactiva el tema oscuro de Windows al instante.
- **Auto-ocultar:** el notch se esconde hacia arriba cuando no lo usas y aparece al llevar el ratón al borde de arriba.
- **Botones:** recorte de pantalla, archivos, calculadora, notificaciones, configuración y bloquear la PC.
- **Volumen**, igual que en Inicio, y **brillo** en laptops y monitores compatibles.

**Trabajo**
- **Cronómetro por proyecto:** crea o elige un proyecto, inicia, pausa y termina sesiones. Muestra cuánto llevas hoy y esta semana.
  Todo se guarda en `Documentos\BarraIOS\horas-por-proyecto.csv` (se abre en Excel), útil para cobrar o reportar horas.
- **Archivos recientes:** los documentos de uso general que abriste hace poco (PDF, Word, Excel, PowerPoint, texto, imágenes, audio y video), tomados de la lista de "Recientes" de Windows. Un clic y se abre.

En la cabecera del panel: clima, fecha, conexión, uso de **CPU** y **RAM**, batería (en laptops) y el botón **^** para abrir los **iconos ocultos** de la bandeja de Windows.

### Avisos automáticos (como en el iPhone)
- Al cambiar el volumen.
- Al empezar una canción nueva.
- Al conectar el cargador.

### Apariencia
- **Fondo del notch:** Negro, Transparente mate (oscuro) o Transparente mate (claro). Los fondos mate desenfocan lo que hay detrás, como un vidrio esmerilado.
- **Tamaño:** Normal, 115 %, 125 %, 150 % o 175 %.
- El notch siempre queda por encima de todas las ventanas, y se aparta solo en juegos y videos a pantalla completa.

---

## El dock

Viene activado desde la instalación y oculta la barra de tareas de Windows. Para quitarlo o volver a mostrarlo: clic derecho en el notch → Mostrar el dock (al quitarlo, la barra de Windows vuelve).

### Apps
- **Anclar / desanclar:** clic derecho en un icono → *Anclar al dock* o *Desanclar del dock*.
- **Apps abiertas sin anclar** aparecen a la derecha del separador. Las ancladas que estén abiertas muestran un puntito debajo, como en Windows.
- **Ordenar:** mantén presionado un icono y arrástralo. Si era una app abierta, queda anclada en ese lugar.
- **Clic:** abre la app, la trae al frente o la minimiza si ya estaba al frente. Si tiene varias ventanas abiertas, cada clic pasa a la siguiente.
- Reconoce correctamente las **apps de la Microsoft Store** (WhatsApp, Calculadora…), **Git Bash** y las **apps web** instaladas desde Chrome, Edge o Brave, con su icono y nombre reales.

### Arrastrar archivos
- Mantén un archivo sobre el icono de una app **medio segundo**: esa app pasa al frente (o se abre) para que lo sueltes dentro, por ejemplo en un chat de WhatsApp.
- Si lo sueltas sobre el icono de un programa normal (VS Code, Word…), el archivo se abre con él.
- Si arrastras un `.exe` o un acceso directo a una zona vacía del dock, se ancla.

### Efecto al pasar el ratón
- **Estilo iPad** (por defecto): solo crece y flota el icono señalado, con una sombra suave. Nada más se mueve.
- **Estilo Mac (lupa):** los iconos vecinos también crecen y se apartan.

### Apariencia
- **Tamaño del dock:** Muy pequeño, Pequeño, Normal, Grande o Muy grande.
- **Fondo del dock:** Negro, Transparente mate (oscuro) o Transparente mate (claro).

### Barra de tareas de Windows
- **Ocultar la barra de tareas de Windows:** con el dock abierto, la barra de Windows se esconde del todo y ya no asoma al tocar el borde de abajo.
- Al cerrar el dock o el programa, la barra de Windows vuelve a aparecer.
- Con la barra oculta, las ventanas se **minimizan con una animación como la de Windows 11** (se encogen, viajan y se desvanecen), pero hacia su icono en el dock.

---

## Menú de clic derecho

**En el notch**
| Opción | Qué hace |
|---|---|
| Estilo | Notch, Barra negra, Semitransparente o Cristal |
| Fondo del notch | Negro / Transparente mate (oscuro) / (claro) |
| Tamaño | Escala del notch |
| Mostrar segundos | Hora con segundos |
| Iconos ocultos (bandeja) | Abre la flechita de la bandeja de Windows |
| Proyecto / cronómetro… · Abrir registro de horas | Pestaña Trabajo |
| Ciudad del clima… · Actualizar clima | Clima |
| Iniciar con Windows | Abrir al encender la PC |
| Mostrar el dock · Ocultar la barra de tareas de Windows | Dock |
| Administrador de tareas · Salir | — |

**En el dock:** Anclar / Desanclar, Abrir, Cerrar ventana, Tamaño del dock, Fondo del dock, Efecto (iPad / Mac), Añadir app al dock…, Ocultar la barra de tareas de Windows y Quitar el dock.

---

## Privacidad: qué hace con tu PC

- **Internet:** solo para el clima, con [Open-Meteo](https://open-meteo.com/) (gratis y sin cuenta). Si no eliges una ciudad, la detecta por tu IP con `ip-api.com`. Para evitarlo, clic derecho → *Ciudad del clima…*.
- **Configuración:** se guarda en el registro, en `HKEY_CURRENT_USER\Software\BarraIOS`.
- **Inicio con Windows:** solo si activas la opción.
- **Archivos:** solo escribe `Documentos\BarraIOS\horas-por-proyecto.csv`. Lee la lista de "Recientes" de Windows para mostrar tus documentos recientes; no revisa tus carpetas.
- **Fondos mate:** para el desenfoque, toma cada cierto tiempo una captura de la zona que queda detrás del notch o del dock. Esa imagen se queda en la memoria y nunca se guarda ni se envía a ningún lado. Durante esa captura, el notch y el dock se excluyen de las grabaciones de pantalla.
- **Animación de minimizar:** mientras la barra de Windows está oculta, se apaga la animación propia de Windows (que apunta a la barra escondida). Ese cambio no se guarda y se restablece al mostrar la barra, al cerrar el dock o al reiniciar la sesión.
- **Memoria:** usa aproximadamente entre 20 y 40 MB de RAM.

---

## Desinstalar

1. Clic derecho en el notch → desmarca **Iniciar con Windows**.
2. Clic derecho → **Salir**.
3. Borra la carpeta del programa.
4. (Opcional) Borra la carpeta `Documentos\BarraIOS` y la clave del registro `HKEY_CURRENT_USER\Software\BarraIOS`.

---

## Solución de problemas

**Me quedé sin barra de tareas de Windows**
Abre el programa y vuelve a marcar o desmarcar *Ocultar la barra de tareas de Windows*. Si el programa no abre: pulsa `Ctrl + Shift + Esc`, busca **Explorador de Windows**, haz clic derecho y elige **Reiniciar**.

**Hubo un error al compilar**
Revisa que `BarraIOS.cs`, `Dock.cs` y `COMPILAR.bat` estén en la misma carpeta, y vuelve a ejecutar `COMPILAR.bat`.

**El fondo mate se ve sin desenfoque**
El desenfoque necesita Windows 10 versión 2004 o posterior. En versiones anteriores solo se aplica el tinte.

---

## Archivos del proyecto

| Archivo | Qué es |
|---|---|
| `BarraIOS.cs` | Notch, panel, barra y opciones |
| `Dock.cs` | Dock, animación de minimizar y vidrio esmerilado |
| `COMPILAR.bat` | Compila y abre el programa |
| `README.md` | Este archivo |
| `capturas/` | Imágenes que se muestran en este README |

`BarraIOS.exe` no se sube al repositorio: cada persona lo genera con `COMPILAR.bat`.

---

## Créditos

Proyecto original de *Santiago Chavez Chicoma*. Mejoras de *Jeyson Chavez Cojal*.
