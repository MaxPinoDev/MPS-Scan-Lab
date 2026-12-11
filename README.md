# MPS Scan Lab

App de escritorio para Windows que mejora la experiencia de escaneo en la
multifunción **Brother DCP-T520W** (y en general en cualquier escáner con
driver WIA), cubriendo justamente las opciones que el software original trae
limitadas o inexistentes.

> ## ⚠️ Aviso importante — lee esto primero
>
> - **Este proyecto NO pretende reemplazar el software oficial de Brother**
>   (iPrint&Scan). Es una **herramienta de apoyo**: un complemento para la
>   gestión del escaneo que llena vacíos concretos del software original.
>   Para mantenimiento del equipo, tinta, firmware y funciones exclusivas del
>   hardware, sigue usando el software y los drivers oficiales de Brother.
> - **No está afiliado a, respaldado por, ni relacionado con** Brother
>   Industries, Ltd. "Brother" e "iPrint&Scan" son marcas de sus respectivos
>   titulares y solo se mencionan de forma descriptiva (compatibilidad).
> - **No contiene código, bibliotecas ni recursos de Brother.** Se comunica
>   con el escáner exclusivamente por **WIA (Windows Image Acquisition)**, la
>   interfaz estándar de Windows. No se distribuye ni se hace ingeniería
>   inversa de binarios de Brother.
> - **Licencia libre no comercial**: puedes usarlo, modificarlo y compartirlo
>   gratis; no se permite venderlo ni cobrar por él. Ver [LICENSE](LICENSE).

---

## ¿Por qué existe?

El software oficial de Brother, aunque cumple su función básica, trae
limitaciones que complican el trabajo diario con documentos:

1. **Recorte automático agresivo**: su motor nativo aplica un recorte
   automático que puede cortar contenido, incluso cuando el documento entra
   completo en el cristal.
2. **La vista previa no permite ajustar la zona a escanear** ni hacer zoom.
3. **No permite recortar** lo escaneado después.
4. **No permite reordenar las hojas** antes de armar el archivo final.
5. **Es pesada y lenta**: carga componentes web (WebView2), servicios en la
   nube y verificaciones de actualización antes de dejar escanear.
6. **Sin modo para documentos más grandes que el cristal** (oficio): hay que
   escanear por partes a mano y unirlas con un editor de imágenes.
7. **Sin modo cómodo de 2 caras** en un solo paso guiado para este modelo.

MPS Scan Lab ataca exactamente esos puntos.

## Características destacadas

### 📄 Modo 2 caras (1 hoja)
Para cédulas, carnets y documentos de dos caras: escaneas la **cara 1**, das
vuelta la hoja, escaneas la **cara 2**, y la app las **combina automáticamente
en una sola imagen** (cara 1 arriba, cara 2 abajo), lista para imprimir o
archivar. También hay un botón manual **"Combinar 2 caras"** para unir dos
páginas ya escaneadas cuando quieras.

### 📜 Modo Oficio (2 pasadas y unir)
Para hojas **más grandes que el cristal** (tamaño oficio, por ejemplo): la app
guía dos pasadas con superposición de 2–3 cm y **une las partes en una sola
página automáticamente**:

- Búsqueda del punto de unión por **correlación de textura** con **consenso de
  franjas verticales** (tolera que el papel esté corrido o deformado).
- **Corrección vertical por columnas** para compensar la deformación del papel
  entre pasadas, más **fundido progresivo** en la costura: el empalme queda
  imperceptible incluso dentro de renglones de texto.
- Si la unión no puede determinarse con seguridad, **avisa y conserva las dos
  partes**: nunca pierde lo escaneado.
- Con el auto-recorte desactivado, **no corta nada**: la hoja completa queda
  entera, incluyendo franjas del cristal si las hubiera.

### ✂️ Recorte automático propio (opcional y honesto)
A diferencia del recorte agresivo del software original, el recorte automático
de MPS Scan Lab es **determinista y conservador**: detecta el contenido real
del documento (texto, firmas, sellos) con margen configurable y **nunca recorta
más allá del contenido detectado**. Solo se aplica si el usuario lo pide; y
puede recalcular el recorte sobre cualquier página ya escaneada con un botón.

### 🔍 Vista previa real, manipulable y precisa
- **Vista previa rápida** a baja resolución en segundos.
- **Recuadro de escaneo** con 8 tiradores para ajustar, arrastrable por su
  borde, y posibilidad de marcar un área nueva directamente.
- **Mano para desplazar la página** arrastrando en cualquier parte.
- **Zoom centrado en el puntero** con la rueda del mouse.
- **El escaneo final usa EXACTAMENTE el área del recuadro**, a la resolución
  elegida: lo que ves es lo que sale, sin recortes ocultos del driver.

### 🗂 Gestión de páginas antes de exportar
- **Lista de páginas reordenable** arrastrando.
- **Rotar** ↺/↻ cada página (con selección múltiple), eliminar, subir/bajar.
- **Exportar a PDF multipágina** (JPEG embebido **sin recompresión**, con el
  tamaño físico real según los dpi del escaneo) o a **imágenes JPG** por página.
- Nombre de archivo personalizado para cada tanda.

### ⚡ Ligera y local
- Interfaz nativa WPF estilo macOS claro, **inicio inmediato**.
- **Sin WebView2, sin Azure, sin cuentas, sin telemetría**: todo el proceso es
  local y offline.
- Ajustes persistentes (escáner, resolución, color, área, opciones) en un
  `mpsscanlab.ini` junto al ejecutable.

## Comparación con el software original

| Capacidad | Brother iPrint&Scan | MPS Scan Lab |
|---|---|---|
| Recorte automático | Agresivo, puede cortar contenido | Opcional, conservador, respeta el contenido |
| Ajustar la zona de escaneo en la vista previa | ✗ | ✓ (tiradores, borde, área nueva, paneo con la mano, zoom al puntero) |
| El escaneo respeta exactamente el área elegida | ✗ | ✓ |
| Documentos más grandes que el cristal (oficio) | ✗ (manual, con editor externo) | ✓ 2 pasadas guiadas + unión automática con corrección de deformación |
| Documentos de 2 caras en una imagen | Limitado / según modelo | ✓ Modo guiado + botón manual de combinación |
| Reordenar / rotar / eliminar páginas antes de exportar | ✗ | ✓ |
| Recortar una página ya escaneada | ✗ | ✓ (manual o automático) |
| Peso y arranque | Pesada (WebView2, nube, updates) | Ligera, nativa, inicio inmediato |
| Funciona sin conexión | Parcial | ✓ 100 % offline |

## Cómo se construye y ejecuta

No necesita SDK de .NET ni paquetes NuGet: usa el compilador Roslyn de
Visual Studio Build Tools junto con .NET Framework 4.8 (incluido en Windows).

```cmd
build.cmd
```

Genera `bin\MPSScanLab.exe`. Doble clic y listo.

**Requisitos**
- Windows 10/11 con .NET Framework 4.8 (viene de fábrica).
- VS 2022 Build Tools (solo para compilar; no hace falta para usar la app).
- El escáner con su driver WIA instalado (probado en Brother DCP-T520W).

## Arquitectura

```
src\
  App.cs                    Punto de entrada (STAThread, sin XAML)
  Core\
    Models.cs               ScanPage (JPEG crudo + recorte + rotación), NormRect
    Settings.cs             Ajustes persistentes (INI simple)
    WiaBackend.cs           COM dinámico → wiaaut.dll. Resuelve propiedades
                            POR NOMBRE (el driver de Brother usa IDs no
                            estándar). Transfer con fallback JPEG→PNG→BMP.
    ScanEngine.cs           Hilo STA persistente con Dispatcher + API asíncrona
  Services\
    ImageService.cs         Detección de contenido, unión de oficio
                            (correlación + consenso de franjas + corrección
                            por columnas + fundido), combinación 2 caras
    PdfWriter.cs            PDF multipágina mínimo (DCTDecode, sin dependencias)
  UI\
    MainWindow.cs           Interfaz completa construida en código
    CropCanvas.cs           Lienzo de recorte: tiradores, paneo, zoom al puntero
tests\
  TestAutoCrop.cs           Pruebas del recorte automático
  TestUnir.cs               Pruebas de la unión de oficio (8 casos, incluida
                            deformación de papel y ambigüedades)
  TestBanded.cs             Diagnóstico de transferencia por bandas
ANALISIS.md                 Análisis técnico del ecosistema de software Brother
```

### Hallazgos técnicos del driver (por qué el backend es distinto)

1. **IDs desplazados**: el driver WIA de la serie expone `Horizontal
   Resolution` con id 6147 (estándar: 6146) y demás IDs corridos; las
   resoluciones son listas, no rangos. El backend resuelve propiedades **por
   nombre**, así funciona con este driver y con drivers estándar.
2. **El driver devuelve BMP** aunque se pida JPEG: el backend prueba
   JPEG → PNG → BMP y convierte si hace falta.
3. **WIA exige STA persistente**: el motor mantiene un hilo STA dedicado con
   bomba de mensajes para evitar errores de COM ("RCW separated").
4. **Sin recortes del driver**: se escanea el área exacta pedida y el recorte
   se decide en la app, no en capas ocultas del software del fabricante.

El análisis completo del ecosistema de software de Brother está en
[ANALISIS.md](ANALISIS.md).

## Limitaciones conocidas

- Probado principalmente en **Brother DCP-T520W**; el backend es WIA
  estándar, por lo que otros escáneres deberían funcionar (feedback bienvenido).
- La vista previa progresiva en vivo está limitada por el driver de este
  modelo (entrega la imagen completa al final del barrido mecánico); por eso
  la vista previa es a baja resolución y el escaneo final a la elegida.
- El modo Oficio requiere papel rígido/plano: deformaciones muy grandes del
  papel pueden impedir la unión (en ese caso se conservan las dos partes).

## Licencia

Licencia libre **no comercial**: usa, estudia, modifica y comparte el proyecto
sin cargo; no está permitido venderlo ni cobrar por él. El texto completo está
en [LICENSE](LICENSE). Este proyecto no incluye ni distribuye software de
terceros con derechos reservados y no pretende sustituir al software oficial
del fabricante, sino acompañarlo.

## Agradecimientos

- A la comunidad de ingeniería inversa y a las herramientas open source que
  hicieron posible entender el comportamiento del ecosistema del fabricante.
- A todos los que reporten problemas y propongan mejoras: ¡las PRs son
  bienvenidas!
