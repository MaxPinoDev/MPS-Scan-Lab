using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PrintLabScan.Core;
using PrintLabScan.Services;
// Alias: "Path" colisiona entre System.IO.Path y System.Windows.Shapes.Path.
using Path = System.IO.Path;

namespace PrintLabScan.UI
{
    /// <summary>
    /// Ventana principal: panel de ajustes + vista previa con recorte +
    /// lista de páginas reordenable + exportación PDF/imagen.
    /// </summary>
    public class MainWindow : Window
    {
        private readonly Ajustes _ajustes;
        private readonly ScanEngine _motor = new ScanEngine();

        private ComboBox _comboDispositivos;
        private ComboBox _comboResolucion;
        private ComboBox _comboColor;
        private CheckBox _chkAutoRecorte;
        private CheckBox _chkDosCaras;
        private CheckBox _chkOficio;
        private ComboBox _comboDpiVistaPrevia;
        private TextBox _txtNombreSalida;
        private CropCanvas _lienzo;
        private ListBox _listaPaginas;
        private TextBlock _status;
        private ProgressBar _progreso;
        private System.Windows.Threading.DispatcherTimer _timerProgreso;
        private DateTime _inicioProgreso;
        private double _segundosEsperados = 10;
        private Button _btnEscanear;
        private Button _btnVistaPrevia;
        private TextBlock _infoArea;
        private bool _ocupado;
        private BitmapSource _bitmapVistaPrevia;
        /// <summary>Área del cristal (normalizada) que representa la imagen mostrada en la vista previa.</summary>
        private NormRect _baseVista = NormRect.Full;

        // Vista previa EN VIVO (transferencia por bandas).
        private WriteableBitmap _bmpViva;
        private int _vivoAncho = -1, _vivoAlto = -1;

        public ObservableCollection<ScanPage> Paginas { get; } = new ObservableCollection<ScanPage>();

        public MainWindow()
        {
            _ajustes = Ajustes.Cargar();

            Title = "MPS Scan Lab";
            Width = 1280;
            Height = 820;
            MinWidth = 1040;
            MinHeight = 660;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7));
            Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F));

            // Ícono de la app (embebido como recurso Win32 + WPF).
            try
            {
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                    new Uri("pack://application:,,,/app.ico"));
            }
            catch { /* sin ícono no pasa nada */ }

            Content = ConstruirInterfaz();
            CargarAjustesEnControles();

            // Diagnóstico del auto-recorte al log de la app.
            ImageService.LogAutoRecorte = m => Core.WiaBackend.Log(m);

            Loaded += async (_, __) => await AlIniciar();
            Closing += (_, __) => GuardarAjustesDesdeControles();
        }

        #region Interfaz

        private UIElement ConstruirInterfaz()
        {
            // Barras de desplazamiento claras, redondeadas y con buen contraste.
            EstilizarScrollBars();

            // Raíz: [barra lateral | contenido] + barra de estado abajo.
            var raiz = new Grid();
            raiz.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(268) });
            raiz.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            raiz.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            raiz.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---------- Barra lateral ----------
            var lateral = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xF1)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xE2)),
                BorderThickness = new Thickness(0, 0, 1, 0)
            };
            var panelLateral = new DockPanel();

            // Contenido de la barra lateral (scrollable).
            var scrollLateral = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12, 4, 12, 12),
                Background = Brushes.Transparent
            };
            scrollLateral.Content = PanelLateral();
            panelLateral.Children.Add(scrollLateral);

            lateral.Child = panelLateral;
            Grid.SetColumn(lateral, 0);
            Grid.SetRow(lateral, 0);
            raiz.Children.Add(lateral);

            // ---------- Contenido: vista previa + páginas ----------
            var contenido = new Grid { Margin = new Thickness(14) };
            contenido.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contenido.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

            // Tarjeta de vista previa (fondo GRIS para dar contraste a lo escaneado).
            var tarjetaPreview = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xCE)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12)
            };
            var centro = new DockPanel();

            var infoBar = new DockPanel { Margin = new Thickness(4, 0, 4, 8), LastChildFill = true };
            infoBar.Children.Add(new TextBlock
            {
                Text = "Vista previa — arrastre el borde verde para mover el área, tiradores para ajustar, rueda para zoom, mano para desplazar la página",
                Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0x86, 0x8B)),
                TextWrapping = TextWrapping.Wrap
            });
            _infoArea = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(_infoArea, Dock.Right);
            infoBar.Children.Add(_infoArea);
            DockPanel.SetDock(infoBar, Dock.Top);
            centro.Children.Add(infoBar);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xCE))
            };
            _lienzo = new CropCanvas();
            _lienzo.CambioArea += AreaCambiada;
            _lienzo.ScrollPadre = scroll;
            scroll.Content = _lienzo;
            centro.Children.Add(scroll);

            tarjetaPreview.Child = centro;
            Grid.SetColumn(tarjetaPreview, 0);
            contenido.Children.Add(tarjetaPreview);

            // Tarjeta de páginas.
            var tarjetaPaginas = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(12, 0, 0, 0),
                Padding = new Thickness(10)
            };
            tarjetaPaginas.Child = PanelPaginas();
            Grid.SetColumn(tarjetaPaginas, 1);
            contenido.Children.Add(tarjetaPaginas);

            Grid.SetColumn(contenido, 1);
            Grid.SetRow(contenido, 0);
            raiz.Children.Add(contenido);

            // ---------- Barra de estado ----------
            var barraEstado = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xF1)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xE2)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 6, 14, 6)
            };
            var panelEstado = new DockPanel { LastChildFill = true };
            // Barra de progreso real: ocupa desde el texto de estado hasta el
            // borde derecho de la ventana; el avance lo maneja el reloj de
            // estimación (calibrado por dpi/área) y termina en 100 % al terminar.
            _progreso = new ProgressBar
            {
                Height = 8,
                Minimum = 0,
                Maximum = 100,
                Margin = new Thickness(14, 0, 2, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xE2)),
                Visibility = Visibility.Collapsed
            };
            _status = new TextBlock
            {
                Text = "Listo.",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x43))
            };
            DockPanel.SetDock(_status, Dock.Left);
            panelEstado.Children.Add(_status);
            panelEstado.Children.Add(_progreso); // último hijo: llena el resto
            barraEstado.Child = panelEstado;
            Grid.SetColumnSpan(barraEstado, 2);
            Grid.SetRow(barraEstado, 1);
            raiz.Children.Add(barraEstado);

            _timerProgreso = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timerProgreso.Tick += (_, __) => AvanzarProgresoEstimado();

            _motor.Estado += m => Dispatcher.BeginInvoke(() => _status.Text = m);
            _motor.ProgresoVivo += (a, h, bpp, td, filas, datos) =>
                Dispatcher.BeginInvoke(new Action(() => MostrarProgresoVivo(a, h, bpp, td, filas, datos)));
            return raiz;
        }

        private UIElement PanelLateral()
        {
            var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };

            // --- Sección ESCÁNER ---
            panel.Children.Add(Titulo("ESCÁNER"));
            _comboDispositivos = new ComboBox
            {
                ToolTip = "Escáner WIA seleccionado"
            };
            _comboDispositivos.SelectionChanged += async (_, __) => await AlCambiarDispositivo();
            panel.Children.Add(_comboDispositivos);

            var filaRefresco = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            _btnVistaPrevia = Boton("📷  Vista previa", async (_, __) => await VistaPreviaAsync());
            _btnVistaPrevia.MinWidth = 108;
            filaRefresco.Children.Add(_btnVistaPrevia);
            _btnEscanear = Boton("＋ Escanear página", async (_, __) => await EscanearAsync(), primario: true);
            filaRefresco.Children.Add(_btnEscanear);
            var btnActualizar = Boton("⟳", async (_, __) => await ActualizarDispositivosAsync(true));
            btnActualizar.ToolTip = "Buscar escáneres de nuevo";
            btnActualizar.Padding = new Thickness(10, 6, 10, 6);
            filaRefresco.Children.Add(btnActualizar);
            panel.Children.Add(filaRefresco);

            panel.Children.Add(Separador());

            // --- Sección AJUSTES ---
            panel.Children.Add(Titulo("AJUSTES"));
            panel.Children.Add(Etiqueta("Resolución"));
            _comboResolucion = new ComboBox();
            foreach (var dpi in new[] { 100, 150, 200, 300, 600, 1200 })
                _comboResolucion.Items.Add(new ComboBoxItem { Content = dpi + " dpi", Tag = dpi });
            panel.Children.Add(_comboResolucion);

            panel.Children.Add(Etiqueta("Modo de color"));
            _comboColor = new ComboBox();
            _comboColor.Items.Add(new ComboBoxItem { Content = "Color", Tag = ColorMode.Color });
            _comboColor.Items.Add(new ComboBoxItem { Content = "Escala de grises", Tag = ColorMode.EscalaDeGrises });
            _comboColor.Items.Add(new ComboBoxItem { Content = "Blanco y negro", Tag = ColorMode.BlancoYNegro });
            panel.Children.Add(_comboColor);

            panel.Children.Add(Etiqueta("Vista previa"));
            _comboDpiVistaPrevia = new ComboBox();
            foreach (var dpi in new[] { 100, 150, 200 })
                _comboDpiVistaPrevia.Items.Add(new ComboBoxItem { Content = dpi + " dpi", Tag = dpi });
            _comboDpiVistaPrevia.SelectedIndex = 0;
            _comboDpiVistaPrevia.ToolTip = "100 dpi es el mínimo que soporta el driver. Más dpi = vista previa más nítida pero más lenta.";
            panel.Children.Add(_comboDpiVistaPrevia);

            _chkAutoRecorte = new CheckBox
            {
                Content = "Recorte automático",
                Margin = new Thickness(0, 12, 0, 0),
                ToolTip = "Detecta el documento en la vista previa y ajusta el área (sin usar el recorte del driver de Brother)."
            };
            panel.Children.Add(_chkAutoRecorte);
            var btnAutoRecorte = Boton("Aplicar recorte automático", (_, __) => AplicarAutoRecorte());
            btnAutoRecorte.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(btnAutoRecorte);

            _chkDosCaras = new CheckBox
            {
                Content = "Modo 2 caras (1 hoja)",
                Margin = new Thickness(0, 10, 0, 0),
                ToolTip = "Para cédulas/documentos de dos caras: escanee la cara 1, dé vuelta la hoja y escanee la cara 2; se combinan automáticamente en una sola imagen."
            };
            panel.Children.Add(_chkDosCaras);

            _chkOficio = new CheckBox
            {
                Content = "Oficio: 2 pasadas y unir",
                Margin = new Thickness(0, 8, 0, 0),
                ToolTip = "Para hojas de oficio (más grandes que el cristal): escanee la parte de arriba, mueva el papel y escanee la parte de abajo con 2-3 cm de superposición; la app las une automáticamente haciendo coincidir el contenido."
            };
            panel.Children.Add(_chkOficio);

            var btnAreaCompleta = Boton("Restablecer área completa", (_, __) =>
            {
                _lienzo.ReiniciarArea();
            });
            btnAreaCompleta.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(btnAreaCompleta);

            panel.Children.Add(Separador());

            // --- Sección EXPORTAR ---
            panel.Children.Add(Titulo("EXPORTAR"));
            panel.Children.Add(Etiqueta("Nombre del archivo"));
            _txtNombreSalida = new TextBox
            {
                ToolTip = "Vale solo para esta sesión. Si lo deja vacío se usa un nombre automático (Escaneo_PDF_fecha / Escaneo_Foto_fecha)."
            };
            panel.Children.Add(_txtNombreSalida);
            var btnPdf = Boton("📄  Exportar PDF…", async (_, __) => await ExportarPdfAsync());
            btnPdf.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(btnPdf);
            var btnImagenes = Boton("🖼  Guardar imágenes…", async (_, __) => await ExportarImagenesAsync());
            btnImagenes.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(btnImagenes);

            panel.Children.Add(Separador());
            var info = new TextBlock
            {
                Text = "El escaneo usa exactamente el área del recuadro, sin recorte automático del driver. Arrastre las páginas para reordenarlas antes de exportar.",
                Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0x86, 0x8B)),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11
            };
            panel.Children.Add(info);

            return panel;
        }

        private UIElement PanelPaginas()
        {
            var panel = new DockPanel();

            var lista = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                AllowDrop = true,
                SelectionMode = SelectionMode.Extended
            };
            System.Windows.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(lista, ScrollBarVisibility.Disabled);
            var plantilla = new DataTemplate();
            var f = new FrameworkElementFactory(typeof(Border));
            f.SetValue(Border.PaddingProperty, new Thickness(8));
            f.SetValue(Border.MarginProperty, new Thickness(2));
            f.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            f.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)));
            f.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE8)));
            f.SetValue(Border.BorderThicknessProperty, new Thickness(1));

            var stack = new FrameworkElementFactory(typeof(StackPanel));

            var num = new FrameworkElementFactory(typeof(TextBlock));
            num.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Numero")
            {
                StringFormat = "Página {0}",
                Converter = null
            });
            num.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)));
            num.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            stack.AppendChild(num);

            var img = new FrameworkElementFactory(typeof(Image));
            img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Thumb"));
            img.SetValue(Image.MaxWidthProperty, 250.0);
            img.SetValue(Image.MaxHeightProperty, 180.0);
            img.SetValue(Image.StretchProperty, Stretch.Uniform);
            stack.AppendChild(img);

            var tam = new FrameworkElementFactory(typeof(TextBlock));
            tam.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("TamanoTexto"));
            tam.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x86, 0x86, 0x8B)));
            tam.SetValue(TextBlock.FontSizeProperty, 11.0);
            stack.AppendChild(tam);

            f.AppendChild(stack);
            plantilla.VisualTree = f;
            lista.ItemTemplate = plantilla;

            // Reordenamiento por arrastre.
            lista.PreviewMouseLeftButtonDown += AlPresionarPagina;
            lista.MouseMove += AlArrastrarPagina;
            lista.Drop += AlSoltarPagina;
            lista.DragOver += (_, e) =>
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            };

            _listaPaginas = lista;

            var tituloPaginas = Titulo("PÁGINAS");
            DockPanel.SetDock(tituloPaginas, Dock.Top);
            panel.Children.Add(tituloPaginas);

            // Grilla de acciones: 3 columnas iguales, botones que ocupan todo el ancho.
            var acciones = new Grid();
            for (int i = 0; i < 3; i++)
                acciones.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            void Agregar(UIElement b, int col, int fila)
            {
                Grid.SetColumn(b, col);
                Grid.SetRow(b, fila);
                acciones.Children.Add(b);
            }
            var bSubir = Boton("▲ Subir", (_, __) => MoverSeleccion(-1));
            bSubir.ToolTip = "Mover la selección una posición arriba";
            var bBajar = Boton("▼ Bajar", (_, __) => MoverSeleccion(1));
            bBajar.ToolTip = "Mover la selección una posición abajo";
            var bEliminar = Boton("🗑 Eliminar", (_, __) => EliminarSeleccion());
            bEliminar.ToolTip = "Eliminar las páginas seleccionadas";
            var bRotarIzq = Boton("↺ Rotar", (_, __) => RotarSeleccion(-90));
            bRotarIzq.ToolTip = "Rotar la selección 90° a la izquierda";
            var bRotarDer = Boton("↻ Rotar", (_, __) => RotarSeleccion(90));
            bRotarDer.ToolTip = "Rotar la selección 90° a la derecha";
            var bLimpiar = Boton("Limpiar", (_, __) => LimpiarPaginas());
            bLimpiar.ToolTip = "Quitar todas las páginas";

            acciones.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            acciones.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            acciones.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bSubir.Margin = new Thickness(0, 0, 3, 6);
            bBajar.Margin = new Thickness(3, 0, 3, 6);
            bEliminar.Margin = new Thickness(3, 0, 0, 6);
            bRotarIzq.Margin = new Thickness(0, 0, 3, 0);
            bRotarDer.Margin = new Thickness(3, 0, 3, 0);
            bLimpiar.Margin = new Thickness(3, 0, 0, 0);
            Agregar(bSubir, 0, 0);
            Agregar(bBajar, 1, 0);
            Agregar(bEliminar, 2, 0);
            Agregar(bRotarIzq, 0, 1);
            Agregar(bRotarDer, 1, 1);
            Agregar(bLimpiar, 2, 1);

            var btnDosCaras = Boton("🪪 Combinar 2 caras", (_, __) => CombinarDosCaras());
            btnDosCaras.ToolTip = "Une dos páginas en una sola hoja (cara 1 arriba, cara 2 abajo). Con Ctrl puede elegir cuáles; si no, usa las dos últimas.";
            Grid.SetColumnSpan(btnDosCaras, 3);
            Grid.SetRow(btnDosCaras, 2);
            btnDosCaras.Margin = new Thickness(0, 6, 0, 0);
            acciones.Children.Add(btnDosCaras);
            DockPanel.SetDock(acciones, Dock.Bottom);
            panel.Children.Add(acciones);

            var envolturaLista = new Border
            {
                Child = lista,
                Margin = new Thickness(0, 8, 0, 8)
            };
            panel.Children.Add(envolturaLista); // último hijo = llena el resto

            return panel;
        }

        #endregion

        #region Widgets auxiliares

        // Colores del tema (estilo macOS claro).
        internal static readonly Color ColorTexto = Color.FromRgb(0x1D, 0x1D, 0x1F);
        internal static readonly Color ColorTextoSecundario = Color.FromRgb(0x86, 0x86, 0x8B);
        internal static readonly Color ColorAcento = Color.FromRgb(0x0A, 0x84, 0xFF);
        internal static readonly Color ColorBorde = Color.FromRgb(0xD2, 0xD2, 0xD7);

        private static TextBlock Titulo(string t) => new TextBlock
        {
            Text = t,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ColorTextoSecundario),
            Margin = new Thickness(2, 14, 0, 6)
        };

        private static TextBlock Etiqueta(string t) => new TextBlock
        {
            Text = t,
            Margin = new Thickness(2, 8, 0, 3),
            FontSize = 12,
            Foreground = new SolidColorBrush(ColorTexto)
        };

        private static FrameworkElement Separador() => new Border
        {
            Height = 1,
            Margin = new Thickness(2, 16, 2, 4),
            Background = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xDD))
        };

        private static Button Boton(string texto, RoutedEventHandler click, bool primario = false)
        {
            var b = new Button
            {
                Content = texto,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                Template = PlantillaBotonMac(primario),
                Foreground = primario
                    ? Brushes.White
                    : (Brush)new SolidColorBrush(ColorTexto)
            };
            b.Click += click;
            return b;
        }

        /// <summary>Plantilla de botón estilo macOS: pastilla redondeada, hover y pressed.</summary>
        private static ControlTemplate PlantillaBotonMac(bool primario)
        {
            string fondo = primario ? "#0A84FF" : "#FFFFFF";
            string borde = primario ? "#0A84FF" : "#D2D2D7";
            string hover = primario ? "#2F95FF" : "#F0F0F2";
            string apretado = primario ? "#0067D6" : "#E2E2E7";
            string xaml = $@"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                                            xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
                                            TargetType=""Button"">
                <Border x:Name=""fondo""
                        Background=""@FONDO""
                        BorderBrush=""@BORDE""
                        BorderThickness=""1""
                        CornerRadius=""7""
                        Padding=""{{TemplateBinding Padding}}"">
                    <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""
                                      RecognizesAccessKey=""True""/>
                </Border>
                <ControlTemplate.Triggers>
                    <Trigger Property=""IsMouseOver"" Value=""True"">
                        <Setter TargetName=""fondo"" Property=""Background"" Value=""@HOVER""/>
                    </Trigger>
                    <Trigger Property=""IsPressed"" Value=""True"">
                        <Setter TargetName=""fondo"" Property=""Background"" Value=""@APRETADO""/>
                    </Trigger>
                    <Trigger Property=""IsEnabled"" Value=""False"">
                        <Setter TargetName=""fondo"" Property=""Opacity"" Value=""0.45""/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>";
            // Placeholders @NOMBRE: evito las llaves { } dentro del XAML, que se
            // interpretarían como markup extensions (por eso no arrancaba la app).
            xaml = xaml
                .Replace("@FONDO", fondo).Replace("@BORDE", borde)
                .Replace("@HOVER", hover).Replace("@APRETADO", apretado);
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        /// <summary>
        /// Barras de desplazamiento finas, redondeadas y con buen contraste
        /// (estilo macOS claro) para toda la ventana.
        /// </summary>
        private void EstilizarScrollBars()
        {
            const string xaml = @"<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                                   xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
                                   TargetType=""ScrollBar"">
                <Setter Property=""Background"" Value=""Transparent""/>
                <Setter Property=""Width"" Value=""12""/>
                <Setter Property=""Template"">
                    <Setter.Value>
                        <ControlTemplate TargetType=""ScrollBar"">
                            <Track x:Name=""PART_Track""
                                   Value=""{TemplateBinding Value}""
                                   Minimum=""{TemplateBinding Minimum}""
                                   Maximum=""{TemplateBinding Maximum}""
                                   ViewportSize=""{TemplateBinding ViewportSize}""
                                   Orientation=""{TemplateBinding Orientation}"">
                                <Track.Style>
                                    <Style TargetType=""Track"">
                                        <Setter Property=""IsDirectionReversed"" Value=""True""/>
                                        <Style.Triggers>
                                            <Trigger Property=""Orientation"" Value=""Horizontal"">
                                                <Setter Property=""IsDirectionReversed"" Value=""False""/>
                                            </Trigger>
                                        </Style.Triggers>
                                    </Style>
                                </Track.Style>
                                <Track.Thumb>
                                    <Thumb>
                                        <Thumb.Template>
                                            <ControlTemplate TargetType=""Thumb"">
                                                <Border x:Name=""bd"" Background=""#7E7E88"" BorderBrush=""#3F3F49""
                                                        BorderThickness=""1"" CornerRadius=""4"" Margin=""1""/>
                                                <ControlTemplate.Triggers>
                                                    <Trigger Property=""IsMouseOver"" Value=""True"">
                                                        <Setter TargetName=""bd"" Property=""Background"" Value=""#5E5E68""/>
                                                        <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#2E2E38""/>
                                                    </Trigger>
                                                    <Trigger Property=""IsDragging"" Value=""True"">
                                                        <Setter TargetName=""bd"" Property=""Background"" Value=""#4A4A54""/>
                                                        <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#22222C""/>
                                                    </Trigger>
                                                </ControlTemplate.Triggers>
                                            </ControlTemplate>
                                        </Thumb.Template>
                                    </Thumb>
                                </Track.Thumb>
                            </Track>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
                <Style.Triggers>
                    <Trigger Property=""Orientation"" Value=""Horizontal"">
                        <Setter Property=""Width"" Value=""Auto""/>
                        <Setter Property=""Height"" Value=""12""/>
                    </Trigger>
                </Style.Triggers>
            </Style>";
            try
            {
                var estilo = (Style)System.Windows.Markup.XamlReader.Parse(xaml);

                // Validación: aplicar el estilo a un ScrollBar de prueba y
                // medirlo. Si la plantilla es inválida, se descarta aquí y no
                // rompe la ventana en pleno render.
                var prueba = new System.Windows.Controls.Primitives.ScrollBar { Style = estilo };
                prueba.ApplyTemplate();
                prueba.Measure(new Size(20, 200));
                prueba.Arrange(new Rect(0, 0, 12, 200));

                Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), estilo);
            }
            catch (Exception ex)
            {
                Core.WiaBackend.Log("EstilizarScrollBars: " + ex.Message);
            }
        }

        #endregion

        #region Wrapper para páginas con visual

        /// <summary>Elemento visible de una página en la lista.</summary>
        public class ItemPagina
        {
            public ScanPage Pagina { get; set; }
            public int Numero => Pagina.Numero;
            public ImageSource Thumb { get; set; }
            public string TamanoTexto => $"{Pagina.AnchoPx}×{Pagina.AltoPx}px · {Pagina.Dpi} dpi · {Pagina.TamanoFisicoMm.ancho:0}×{Pagina.TamanoFisicoMm.alto:0}mm";
        }

        #endregion

        #region Eventos UI

        private void AreaCambiada(NormRect area)
        {
            _ajustes.AreaEscaneo = Componer(_baseVista, area);
            Dispatcher.BeginInvoke(() =>
            {
                _infoArea.Text = $"{area.W * 100:0}%×{area.H * 100:0}% de la vista";
            });
        }

        /// <summary>
        /// Convierte una caja normalizada sobre la imagen de vista previa actual
        /// (que representa _baseVista del cristal) a coordenadas de cristal.
        /// </summary>
        private static NormRect Componer(NormRect baseArea, NormRect caja)
        {
            var r = new NormRect(
                baseArea.X + caja.X * baseArea.W,
                baseArea.Y + caja.Y * baseArea.H,
                caja.W * baseArea.W,
                caja.H * baseArea.H);
            r.Clamp();
            return r;
        }

        private async Task AlIniciar()
        {
            await ActualizarDispositivosAsync(false);
        }

        private async Task ActualizarDispositivosAsync(bool manual)
        {
            try
            {
                Ocupado(true, "Buscando escáneres…");
                var dispositivos = await Task.Run(() => _motor.ListarDispositivos());
                _comboDispositivos.Items.Clear();
                foreach (var d in dispositivos)
                    _comboDispositivos.Items.Add(new ComboBoxItem { Content = d.Nombre + (string.IsNullOrEmpty(d.Puerto) ? "" : "  (" + d.Puerto + ")"), Tag = d });

                if (dispositivos.Count == 0)
                {
                    Estado("No se encontraron escáneres. Conecte el DCP-T520W por USB y pruebe ⟳.");
                    return;
                }

                int idx = dispositivos.FindIndex(d => d.Id == _ajustes.IdDispositivo);
                _comboDispositivos.SelectedIndex = idx >= 0 ? idx : 0;
            }
            catch (Exception ex)
            {
                Estado("Error buscando escáneres: " + ex.Message);
                if (manual) MessageBox.Show(this, ex.Message, "MPS Scan Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Ocupado(false, "");
            }
        }

        private async Task AlCambiarDispositivo()
        {
            var item = _comboDispositivos.SelectedItem as ComboBoxItem;
            if (item?.Tag is InfoDispositivo info)
            {
                try
                {
                    Ocupado(true, "Conectando…");
                    await _motor.ConectarAsync(info);
                    _ajustes.IdDispositivo = info.Id ?? "";
                    Estado("Conectado: " + info.Nombre);
                }
                catch (Exception ex)
                {
                    Estado("No se pudo conectar: " + ex.Message);
                }
                finally
                {
                    Ocupado(false, "");
                }
            }
        }

        /// <summary>
        /// Muestra la imagen EN VIVO mientras el escáner entrega bandas:
        /// crea (o reutiliza) un WriteableBitmap y copia las filas ya recibidas.
        /// </summary>
        private void MostrarProgresoVivo(int ancho, int alto, int bpp, bool topDown, int filas, byte[] datos)
        {
            try
            {
                if (ancho <= 0 || alto <= 0 || filas <= 0) return;

                if (_bmpViva == null || _vivoAncho != ancho || _vivoAlto != alto)
                {
                    var formato = bpp == 24 ? PixelFormats.Bgr24
                                : bpp == 8 ? PixelFormats.Gray8
                                : bpp == 1 ? PixelFormats.BlackWhite
                                : PixelFormats.Bgr32;
                    _bmpViva = new WriteableBitmap(ancho, alto, 96, 96, formato, null);
                    _vivoAncho = ancho;
                    _vivoAlto = alto;
                    _bitmapVistaPrevia = _bmpViva;
                    _lienzo.MostrarImagen(_bmpViva);
                    _lienzo.Area = _ajustes.AreaEscaneo;
                    AjustarZoomInicial();
                }

                int stride = ((ancho * bpp + 31) / 32) * 4;
                int headerLen = datos.Length - filas * stride;
                if (headerLen < 0) return;

                int yDestino = topDown ? 0 : Math.Max(0, alto - filas);
                var rect = new Int32Rect(0, yDestino, ancho, filas);
                _bmpViva.WritePixels(rect, datos, stride, headerLen);

                int pct = (int)(100.0 * filas / alto);
                Estado("Escaneando… " + Math.Min(99, pct) + "%");
            }
            catch (Exception ex)
            {
                Core.WiaBackend.Log("MostrarProgresoVivo: " + ex.Message);
            }
        }

        private async Task VistaPreviaAsync()
        {
            if (!Conectado()) return;
            try
            {
                Ocupado(true, "Escaneando vista previa…");
                int dpiPreview = DpiVistaPreviaSeleccionada();
                double segPrev = EstimarSegundosEscaneo(dpiPreview, 8.5, 11.69);
                ProgresoEsperado(segPrev);
                _bmpViva = null; _vivoAncho = -1; _vivoAlto = -1; // reinicia la vista en vivo
                var r = await _motor.EscanearAsync(dpiPreview, ColorMode.Color, null, segPrev);
                var bmp = ImageService.Decodificar(r.Jpeg);
                _bitmapVistaPrevia = bmp;
                _baseVista = NormRect.Full; // la vista previa siempre es la cama completa
                _lienzo.MostrarImagen(bmp);
                _lienzo.Area = _ajustes.AreaEscaneo;
                AjustarZoomInicial();
                Estado("Vista previa lista. Ajuste el recuadro y escanee.");
            }
            catch (Exception ex)
            {
                Ocupado(false, ""); // restaurar la barra ANTES de mostrar el aviso
                Estado(ex.Message);
                MessageBox.Show(this, ex.Message, "Vista previa", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Ocupado(false, "");
            }
        }

        private void AjustarZoomInicial()
        {
            if (_bitmapVistaPrevia == null) return;
            double anchoDisponible = ActualWidth - 230 - 300 - 80;
            double altoDisponible = ActualHeight - 220;
            double zx = anchoDisponible / _bitmapVistaPrevia.PixelWidth;
            double zy = altoDisponible / _bitmapVistaPrevia.PixelHeight;
            _lienzo.Zoom = Math.Max(0.2, Math.Min(1.5, Math.Min(zx, zy)));
        }

        private async Task EscanearAsync()
        {
            if (!Conectado()) return;
            try
            {
                GuardarAjustesDesdeControles();
                Ocupado(true, "Escaneando página…");
                _bmpViva = null; _vivoAncho = -1; _vivoAlto = -1; // reinicia la vista en vivo
                int dpi = ResolucionSeleccionada();
                var modo = ModoColorSeleccionado();

                // Oficio: documento más grande que el cristal → 2 pasadas + unión.
                if (_chkOficio.IsChecked == true)
                {
                    // Mientras se muestra la advertencia no hay escaneo: la barra
                    // no debe avanzar (se reactiva en cada pasada real).
                    PausarProgreso();
                    await EscanearOficioAsync(dpi, modo);
                    return;
                }

                // Área real del cristal = caja dibujada sobre la vista previa,
                // compuesta con el área que representa la vista previa actual.
                var area = Componer(_baseVista, _lienzo.Area);
                _ajustes.AreaEscaneo = area;
                bool completa = area.W >= 0.999 && area.H >= 0.999;
                NormRect? areaParam = completa ? (NormRect?)null : area;

                ProgresoEsperado(EstimarSegundosEscaneo(dpi,
                    8.5 * (completa ? 1 : area.W), 11.69 * (completa ? 1 : area.H)));

                var r = await _motor.EscanearAsync(dpi, modo, areaParam, _segundosEsperados);

                // La vista previa pasa a mostrar lo recién escaneado.
                var bmpEscaneado = ImageService.Decodificar(r.Jpeg);
                _bitmapVistaPrevia = bmpEscaneado;
                _lienzo.MostrarImagen(bmpEscaneado);
                if (!completa)
                {
                    // La imagen ahora representa SOLO el área escaneada:
                    // la caja se re-referencia (vuelve a cubrir toda la imagen).
                    _baseVista = area;
                    _lienzo.Area = NormRect.Full;
                }
                AjustarZoomInicial();

                AgregarPagina(new ScanPage(r.Jpeg, dpi));

                // Recorte automático tras escanear (opcional).
                if (_chkAutoRecorte.IsChecked == true)
                {
                    var pagina = Paginas[Paginas.Count - 1];
                    var bmp = ImageService.Decodificar(pagina.JpegOriginal);
                    var rect = ImageService.DetectarContenido(bmp, _ajustes.MargenAutoRecortePx);
                    pagina.Recorte = rect;
                    Core.WiaBackend.Log($"Auto-recorte pág {pagina.Numero}: fondo-estimado, rect=" +
                        $"{rect.X:0.###},{rect.Y:0.###} {rect.W:0.###}×{rect.H:0.###}" +
                        (rect.W >= 0.999 && rect.H >= 0.999 ? " (SIN recorte: página completa o en blanco)" : ""));
                    RefrescarPagina(pagina);
                }

                // Modo 2 caras: cada 2 escaneos se combinan en una sola hoja.
                if (_chkDosCaras.IsChecked == true && Paginas.Count % 2 == 0)
                {
                    CombinarUltimasDos();
                    Estado("Página escaneada: caras 1 y 2 combinadas en una sola hoja. Puede seguir con el próximo documento.");
                }
                else if (_chkDosCaras.IsChecked == true)
                {
                    Estado("Cara 1 escaneada. Dé vuelta el documento y escanee la cara 2.");
                }
                else
                {
                    Estado("Página escaneada. Puede escanear otra o exportar.");
                }
            }
            catch (Exception ex)
            {
                Ocupado(false, ""); // restaurar la barra ANTES de mostrar el aviso
                Estado(ex.Message);
                MessageBox.Show(this, ex.Message, "Escaneo", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Ocupado(false, "");
            }
        }

        /// <summary>
        /// Escaneo de oficio (documento más grande que el cristal) en 2 pasadas:
        /// 1) parte superior, 2) parte inferior con 2-3 cm de superposición.
        /// Cada pasada usa el cristal completo (el papel puede colgar de un borde)
        /// y se recorta por contenido; al final se unen buscando la coincidencia
        /// de textura. Si la unión falla, se guardan las dos partes como páginas
        /// separadas para no perder el escaneo.
        /// </summary>
        private async Task EscanearOficioAsync(int dpi, ColorMode modo)
        {
            // El checkbox "Oficio" puede quedar seleccionado por error: la
            // primera advertencia permite Cancelar para salir sin escanear.
            var empezar = DialogoApp(
                "Oficio 2 pasadas",
                "OFICIO — Pasada 1 de 2\n\n" +
                "Coloque la parte SUPERIOR del documento en el cristal (lo que sobre puede colgar afuera) " +
                "y presione Aceptar para escanear.",
                textoCancelar: "Cancelar");
            if (!empezar)
            {
                Estado("Oficio cancelado. No se escaneó nada.");
                return;
            }

            Estado("Oficio 1/2: escaneando la parte superior…");
            double segPasada = EstimarSegundosEscaneo(dpi, 8.5, 11.69);
            ProgresoEsperado(segPasada);
            var r1 = await _motor.EscanearAsync(dpi, modo, null, segPasada); // cristal completo
            var bmp1 = ImageService.Decodificar(r1.Jpeg);
            _bitmapVistaPrevia = bmp1;
            _baseVista = NormRect.Full;
            _lienzo.MostrarImagen(bmp1);
            _lienzo.Area = NormRect.Full;
            AjustarZoomInicial();

            PausarProgreso(); // mientras se confirma la pasada 2 no hay escaneo
            var seguir = DialogoApp(
                "Oficio 2 pasadas",
                "Parte de arriba escaneada.\n\n" +
                "Pasada 2 de 2: deslice el documento para que el cristal muestre la parte INFERIOR que falta, " +
                "incluyendo 2-3 cm de lo ya escaneado (que se vea un pedacito de la parte de arriba).\n\n" +
                "Presione Aceptar para escanear, o Cancelar para conservar solo la parte de arriba.",
                textoCancelar: "Cancelar");
            if (!seguir)
            {
                AgregarPagina(new ScanPage(r1.Jpeg, dpi));
                Estado("Oficio cancelado: se guardó solo la parte superior como página.");
                return;
            }

            Estado("Oficio 2/2: escaneando la parte inferior…");
            segPasada = EstimarSegundosEscaneo(dpi, 8.5, 11.69);
            ProgresoEsperado(segPasada);
            var r2 = await _motor.EscanearAsync(dpi, modo, null, segPasada);
            var bmp2 = ImageService.Decodificar(r2.Jpeg);

            Estado("Uniendo las dos partes…");
            ProgresoEsperado(6);
            BitmapSource unida;
            try
            {
                // Leer el checkbox AQUÍ (hilo de UI): dentro de Task.Run no se
                // puede tocar controles WPF (excepción de subproceso).
                bool recortar = _chkAutoRecorte.IsChecked == true;
                unida = await Task.Run(() =>
                {
                    BitmapSource c1 = bmp1, c2 = bmp2;
                    // Solo recortar por contenido si el usuario pidió recorte
                    // automático. Sin recorte, se unen los escaneos COMPLETOS:
                    // no se corta nada, ni texto ni márgenes.
                    if (recortar)
                    {
                        c1 = ImageService.Cropear(bmp1, ImageService.DetectarContenido(bmp1, _ajustes.MargenAutoRecortePx));
                        c2 = ImageService.Cropear(bmp2, ImageService.DetectarContenido(bmp2, _ajustes.MargenAutoRecortePx));
                    }
                    return ImageService.UnirPartes(c1, c2);
                });
            }
            catch (Exception exUnion)
            {
                // No perder los escaneos: guardar las dos partes como páginas sueltas.
                AgregarPagina(new ScanPage(r1.Jpeg, dpi));
                AgregarPagina(new ScanPage(r2.Jpeg, dpi));
                Core.WiaBackend.Log("Oficio: unión falló: " + exUnion.Message);
                DialogoApp(
                    "Oficio 2 pasadas",
                    "No pude unir las partes automáticamente:\n" + exUnion.Message +
                    "\n\nLas dos partes quedaron guardadas como páginas separadas " +
                    "(puede unirlas a mano con exportar o volver a intentar).");
                Estado("Oficio: unión falló; se guardaron las dos partes como páginas separadas.");
                return;
            }

            // Mostrar el resultado en la vista previa.
            _bitmapVistaPrevia = unida;
            _baseVista = NormRect.Full;
            _lienzo.MostrarImagen(unida);
            _lienzo.Area = NormRect.Full;
            AjustarZoomInicial();

            var jpeg = ImageService.CodificarJpeg(unida, _ajustes.CalidadJpeg);
            AgregarPagina(new ScanPage(jpeg, dpi));
            Estado("Oficio unido en una sola hoja. Puede escanear otro documento o exportar.");
        }

        private void AplicarAutoRecorte()
        {            if (_bitmapVistaPrevia == null)
            {
                MessageBox.Show(this, "Haga una vista previa primero.", "MPS Scan Lab", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                // Dump de la vista previa para diagnóstico/afinado del detector.
                try
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(_bitmapVistaPrevia));
                    using (var fs = File.Create(Path.Combine(Path.GetTempPath(), "mps_debug_preview.png")))
                        enc.Save(fs);
                }
                catch { /* el dump es best-effort */ }

                var rect = ImageService.DetectarContenido(_bitmapVistaPrevia, _ajustes.MargenAutoRecortePx);
                _lienzo.Area = rect;
                _ajustes.AreaEscaneo = Componer(_baseVista, rect);
                Core.WiaBackend.Log($"Auto-recorte (vista previa): rect={rect.X:0.###},{rect.Y:0.###} {rect.W:0.###}×{rect.H:0.###}" +
                    (rect.W >= 0.999 && rect.H >= 0.999 ? " (SIN recorte: página completa o en blanco)" : ""));
                Estado("Área ajustada automáticamente al contenido detectado.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "MPS Scan Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private int DpiVistaPreviaSeleccionada()
            => _comboDpiVistaPrevia.SelectedItem is ComboBoxItem i && i.Tag is int d ? d : 100;

        /// <summary>
        /// Combina dos páginas en una sola hoja (cara 1 arriba, cara 2 abajo).
        /// Usa las 2 seleccionadas (Ctrl+clic) o, si no, las dos últimas.
        /// </summary>
        private void CombinarDosCaras()
        {
            ScanPage a, b;
            var seleccionadas = _listaPaginas.SelectedItems.OfType<ItemPagina>().Select(i => i.Pagina).ToList();
            if (seleccionadas.Count == 2)
            {
                a = seleccionadas[0]; b = seleccionadas[1];
            }
            else if (Paginas.Count >= 2)
            {
                a = Paginas[Paginas.Count - 2]; b = Paginas[Paginas.Count - 1];
            }
            else
            {
                MessageBox.Show(this, "Necesito dos páginas para combinar (escanee las dos caras primero).",
                    "Combinar 2 caras", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            CombinarPar(a, b);
        }

        /// <summary>En modo 2 caras: combina las dos últimas páginas escaneadas.</summary>
        private void CombinarUltimasDos()
        {
            if (Paginas.Count >= 2) CombinarPar(Paginas[Paginas.Count - 2], Paginas[Paginas.Count - 1]);
        }

        private void CombinarPar(ScanPage a, ScanPage b)
        {
            try
            {
                var bmpA = a.CrearBitmapVisual();
                var bmpB = b.CrearBitmapVisual();
                int w = Math.Max(bmpA.PixelWidth, bmpB.PixelWidth);
                int gap = Math.Max(24, w / 40); // separación blanca entre caras
                int h = bmpA.PixelHeight + gap + bmpB.PixelHeight;

                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                    dc.DrawImage(bmpA, new Rect((w - bmpA.PixelWidth) / 2.0, 0, bmpA.PixelWidth, bmpA.PixelHeight));
                    dc.DrawImage(bmpB, new Rect((w - bmpB.PixelWidth) / 2.0, bmpA.PixelHeight + gap, bmpB.PixelWidth, bmpB.PixelHeight));
                }
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);

                var jpeg = ImageService.CodificarJpeg(rtb, _ajustes.CalidadJpeg);
                var combinada = new ScanPage(jpeg, a.Dpi);

                int idx = Paginas.IndexOf(a);
                Paginas.Remove(b); b.Dispose();
                Paginas.Remove(a); a.Dispose();
                Paginas.Insert(Math.Max(0, Math.Min(idx, Paginas.Count)), combinada);
                Renumerar();
                Estado("Dos caras combinadas en una sola hoja.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "No se pudieron combinar las caras: " + ex.Message,
                    "Combinar 2 caras", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        #endregion

        #region Páginas

        private void AgregarPagina(ScanPage pagina)
        {
            pagina.Numero = Paginas.Count + 1;
            Paginas.Add(pagina);
            RefrescarLista();
        }

        private void RefrescarPagina(ScanPage pagina)
        {
            RefrescarLista();
        }

        private void RefrescarLista()
        {
            // Preservar la selección entre refrescos (permite girar varias veces seguidas).
            var seleccionada = PaginaSeleccionada;
            _listaPaginas.ItemsSource = null;
            _listaPaginas.ItemsSource = Paginas.Select(p => new ItemPagina
            {
                Pagina = p,
                Thumb = p.CrearBitmapVisual(360)
            }).ToList();
            if (seleccionada != null)
            {
                var item = _listaPaginas.Items.OfType<ItemPagina>().FirstOrDefault(i => i.Pagina == seleccionada);
                if (item != null) _listaPaginas.SelectedItem = item;
            }
        }

        private ScanPage PaginaSeleccionada => (_listaPaginas.SelectedItem as ItemPagina)?.Pagina;

        private void RotarSeleccion(int grados)
        {
            var p = PaginaSeleccionada;
            if (p == null) return;
            int nueva = (((int)p.Rotacion) + grados + 360) % 360;
            p.Rotacion = (PageRotation)nueva;
            RefrescarLista();
        }

        private void EliminarSeleccion()
        {
            var p = PaginaSeleccionada;
            if (p == null) return;
            Paginas.Remove(p);
            p.Dispose();
            Renumerar();
        }

        private void LimpiarPaginas()
        {
            if (Paginas.Count > 0 && MessageBox.Show(this,
                "¿Eliminar todas las páginas escaneadas?", "MPS Scan Lab",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (var p in Paginas) p.Dispose();
            Paginas.Clear();
            Renumerar();
        }

        private void MoverSeleccion(int delta)
        {
            var p = PaginaSeleccionada;
            if (p == null) return;
            int idx = Paginas.IndexOf(p);
            int nuevo = idx + delta;
            if (nuevo < 0 || nuevo >= Paginas.Count) return;
            Paginas.Move(idx, nuevo);
            Renumerar();
        }

        private void Renumerar()
        {
            for (int i = 0; i < Paginas.Count; i++) Paginas[i].Numero = i + 1;
            RefrescarLista();
        }

        // --- Drag & drop de páginas ---
        private Point _inicioDrag;

        private void AlPresionarPagina(object sender, MouseButtonEventArgs e)
        {
            _inicioDrag = e.GetPosition(_listaPaginas);
        }

        private void AlArrastrarPagina(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(_listaPaginas);
            if (Math.Abs(pos.X - _inicioDrag.X) < 6 && Math.Abs(pos.Y - _inicioDrag.Y) < 6) return;
            if (_listaPaginas.SelectedItem == null) return;
            try
            {
                DragDrop.DoDragDrop(_listaPaginas, "mover", DragDropEffects.Move);
            }
            catch { }
        }

        private void AlSoltarPagina(object sender, DragEventArgs e)
        {
            var destino = ObtenerItemEn(e.GetPosition(_listaPaginas));
            var origenItem = _listaPaginas.SelectedItem as ItemPagina;
            if (origenItem == null) return;
            int idxOrigen = Paginas.IndexOf(origenItem.Pagina);
            if (destino == null)
            {
                Paginas.Move(idxOrigen, Paginas.Count - 1);
            }
            else
            {
                int idxDestino = Paginas.IndexOf(destino.Pagina);
                Paginas.Move(idxOrigen, idxDestino);
            }
            Renumerar();
        }

        private ItemPagina ObtenerItemEn(Point p)
        {
            var elem = _listaPaginas.InputHitTest(p) as DependencyObject;
            while (elem != null && !(elem is ListBoxItem))
                elem = VisualTreeHelper.GetParent(elem);
            if (elem is ListBoxItem li)
            {
                int idx = _listaPaginas.ItemContainerGenerator.IndexFromContainer(li);
                if (idx >= 0 && _listaPaginas.Items[idx] is ItemPagina ip) return ip;
            }
            return null;
        }

        #endregion

        #region Exportación

        private async Task ExportarPdfAsync()
        {
            if (Paginas.Count == 0)
            {
                MessageBox.Show(this, "No hay páginas para exportar.", "Exportar PDF", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Documento PDF|*.pdf",
                FileName = NombreSalida("PDF") + ".pdf",
                InitialDirectory = string.IsNullOrEmpty(_ajustes.UltimaCarpetaExport) ? null : _ajustes.UltimaCarpetaExport
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                Ocupado(true, "Generando PDF…");
                await Task.Run(() =>
                {
                    var listaFinal = new List<EntradaPaginaPdf>();
                    foreach (var p in Paginas)
                    {
                        if (p.Recorte.HasValue)
                        {
                            var bmp = p.CrearBitmapVisual(); // ya recortado y rotado
                            var jpeg = ImageService.CodificarJpeg(bmp, _ajustes.CalidadJpeg);
                            bool rotada = ((int)p.Rotacion) % 180 != 0;
                            listaFinal.Add(new EntradaPaginaPdf
                            {
                                Jpeg = jpeg,
                                AnchoPx = bmp.PixelWidth,
                                AltoPx = bmp.PixelHeight,
                                Rotacion = PageRotation.Ninguna,
                                Dpi = Math.Max(50, (int)(p.Dpi / Math.Max(p.Recorte.Value.W, 0.01)))
                            });
                        }
                        else
                        {
                            var (w, h) = DimensionesTrasRecorte(p);
                            listaFinal.Add(new EntradaPaginaPdf
                            {
                                Jpeg = p.JpegOriginal,
                                AnchoPx = w,
                                AltoPx = h,
                                Rotacion = p.Rotacion,
                                Dpi = p.Dpi
                            });
                        }
                    }
                    PdfWriter.EscribirPdf(dlg.FileName, listaFinal);
                });

                _ajustes.UltimaCarpetaExport = Path.GetDirectoryName(dlg.FileName);
                Estado("PDF exportado: " + dlg.FileName);
                AvisoExportado("Exportar PDF", "PDF exportado:\n" + dlg.FileName, dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Exportar PDF", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Ocupado(false, "");
            }
        }

        private (int w, int h) DimensionesTrasRecorte(ScanPage p)
        {
            if (p.Recorte.HasValue)
            {
                int w = Math.Max(1, (int)Math.Round(p.Recorte.Value.W * p.AnchoPx));
                int h = Math.Max(1, (int)Math.Round(p.Recorte.Value.H * p.AltoPx));
                return (w, h);
            }
            return (p.AnchoPx, p.AltoPx);
        }

        /// <summary>
        /// Nombre de archivo para esta sesión: usa el campo "Nombre del archivo"
        /// si tiene algo; si no, un nombre genérico con fecha
        /// (Escaneo_PDF_fecha / Escaneo_Foto_fecha). No se guarda entre sesiones.
        /// </summary>
        private string NombreSalida(string tipo)
        {
            string t = (_txtNombreSalida?.Text ?? "").Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) t = t.Replace(c, '_');
            if (t.Length == 0)
                t = "Escaneo_" + tipo + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            return t;
        }

        /// <summary>
        /// Aviso de exportación terminada, con botón para abrir la carpeta
        /// con el archivo seleccionado en el Explorador.
        /// </summary>
        private void AvisoExportado(string titulo, string mensaje, string archivoSeleccionable)
        {
            var ventana = new Window
            {
                Title = titulo,
                Width = 480,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = Brushes.White
            };

            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock
            {
                Text = mensaje,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(ColorTexto)
            });

            var fila = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };

            var btnAbrir = Boton("📂 Abrir ubicación", (_, __) => ventana.DialogResult = true, primario: true);
            fila.Children.Add(btnAbrir);
            fila.Children.Add(Boton("Cerrar", (_, __) => ventana.DialogResult = false));

            panel.Children.Add(fila);
            ventana.Content = panel;

            var resultado = ventana.ShowDialog();
            if (resultado == true && !string.IsNullOrEmpty(archivoSeleccionable))
            {
                try
                {
                    // Abre el Explorador con el archivo seleccionado.
                    Process.Start("explorer.exe", "/select,\"" + archivoSeleccionable + "\"");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "No se pudo abrir la carpeta: " + ex.Message,
                        titulo, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private async Task ExportarImagenesAsync()
        {
            if (Paginas.Count == 0)
            {
                MessageBox.Show(this, "No hay páginas para guardar.", "Guardar imágenes", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Elija la carpeta donde guardar las imágenes.",
                SelectedPath = string.IsNullOrEmpty(_ajustes.UltimaCarpetaExport) ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) : _ajustes.UltimaCarpetaExport
            };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            try
            {
                Ocupado(true, "Guardando imágenes…");
                string carpeta = dlg.SelectedPath;
                string nombreBase = NombreSalida("Foto");
                bool una = Paginas.Count == 1;
                string primero = null;
                await Task.Run(() =>
                {
                    for (int i = 0; i < Paginas.Count; i++)
                    {
                        var p = Paginas[i];
                        string base_ = Path.Combine(carpeta, una
                            ? nombreBase
                            : nombreBase + "_" + (i + 1).ToString("00"));
                        string archivo = base_ + ".jpg";
                        File.WriteAllBytes(archivo, p.ExportarJpeg(_ajustes.CalidadJpeg));
                        primero ??= archivo;
                    }
                });
                _ajustes.UltimaCarpetaExport = carpeta;
                Estado("Imágenes guardadas en " + carpeta);
                AvisoExportado("Guardar imágenes",
                    (una ? "Imagen guardada:\n" : Paginas.Count + " imágenes guardadas en:\n") + carpeta,
                    primero);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Guardar imágenes", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Ocupado(false, "");
            }
        }

        #endregion

        #region Ajustes <-> controles

        private void CargarAjustesEnControles()
        {
            foreach (ComboBoxItem i in _comboResolucion.Items)
                if ((int)i.Tag == _ajustes.Resolucion) { _comboResolucion.SelectedItem = i; break; }
            foreach (ComboBoxItem i in _comboColor.Items)
                if ((ColorMode)i.Tag == _ajustes.ModoColor) { _comboColor.SelectedItem = i; break; }
            _chkAutoRecorte.IsChecked = _ajustes.AutoRecortePropio;
            _chkOficio.IsChecked = _ajustes.OficioDosPasadas;
            _infoArea.Text = $"{_ajustes.AreaEscaneo.W * 100:0}%×{_ajustes.AreaEscaneo.H * 100:0}% del cristal";
        }

        private void GuardarAjustesDesdeControles()
        {
            if (_comboResolucion.SelectedItem is ComboBoxItem ir) _ajustes.Resolucion = (int)ir.Tag;
            if (_comboColor.SelectedItem is ComboBoxItem ic) _ajustes.ModoColor = (ColorMode)ic.Tag;
            _ajustes.AutoRecortePropio = _chkAutoRecorte.IsChecked == true;
            _ajustes.OficioDosPasadas = _chkOficio.IsChecked == true;
            _ajustes.Guardar();
        }

        private int ResolucionSeleccionada()
            => _comboResolucion.SelectedItem is ComboBoxItem i ? (int)i.Tag : 300;

        private ColorMode ModoColorSeleccionado()
            => _comboColor.SelectedItem is ComboBoxItem i ? (ColorMode)i.Tag : ColorMode.Color;

        private bool Conectado()
        {
            if (_motor.DispositivoActual == null)
            {
                MessageBox.Show(this, "Primero seleccione un escáner en la barra superior.", "MPS Scan Lab", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            return true;
        }

        private void Ocupado(bool ocupado, string mensaje)
        {
            _ocupado = ocupado;
            if (ocupado)
            {
                _progreso.Value = 0;
                _progreso.Visibility = Visibility.Visible;
                _inicioProgreso = DateTime.Now;
                _timerProgreso.Start();
            }
            else
            {
                _timerProgreso.Stop();
                _progreso.Value = 100;
                _progreso.Visibility = Visibility.Collapsed;
            }
            _btnEscanear.IsEnabled = !ocupado;
            _btnVistaPrevia.IsEnabled = !ocupado;
            if (!string.IsNullOrEmpty(mensaje)) Estado(mensaje);
        }

        private void Estado(string mensaje) => _status.Text = mensaje;

        /// <summary>
        /// Diálogo modal con la estética de la app: tarjeta clara con esquinas
        /// redondeadas, título y botones estilo macOS (aceptar azul/primario,
        /// cancelar secundario). Enter acepta; Esc o cerrar cancelan.
        /// Devuelve true solo si el usuario presionó el botón de aceptar.
        /// </summary>
        private bool DialogoApp(string titulo, string mensaje, string textoAceptar = "Aceptar", string textoCancelar = null)
        {
            bool acepto = false;
            var dlg = new Window
            {
                Title = titulo,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = true,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = false
            };

            var btnAceptar = new Button
            {
                Content = textoAceptar,
                IsDefault = true,
                MinWidth = 96,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(14, 7, 14, 7),
                Cursor = Cursors.Hand,
                Template = PlantillaBotonMac(true),
                Foreground = Brushes.White
            };
            btnAceptar.Click += (_, __) => { acepto = true; dlg.Close(); };

            var botones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            botones.Children.Add(btnAceptar);

            if (!string.IsNullOrEmpty(textoCancelar))
            {
                var btnCancelar = new Button
                {
                    Content = textoCancelar,
                    IsCancel = true,
                    MinWidth = 96,
                    Padding = new Thickness(14, 7, 14, 7),
                    Cursor = Cursors.Hand,
                    Template = PlantillaBotonMac(false),
                    Foreground = new SolidColorBrush(ColorTexto)
                };
                btnCancelar.Click += (_, __) => dlg.Close();
                botones.Children.Add(btnCancelar);
            }

            var contenido = new StackPanel { Margin = new Thickness(4) };
            contenido.Children.Add(new TextBlock
            {
                Text = titulo,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F)),
                Margin = new Thickness(0, 0, 0, 10)
            });
            contenido.Children.Add(new TextBlock
            {
                Text = mensaje,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                LineHeight = 19,
                Foreground = new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x43)),
                MaxWidth = 400,
                Margin = new Thickness(0, 0, 0, 18)
            });
            contenido.Children.Add(botones);

            dlg.Content = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(12),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE8)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 20, 24, 20),
                Child = contenido,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 28,
                    ShadowDepth = 3,
                    Opacity = 0.30
                }
            };

            dlg.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { acepto = false; dlg.Close(); }
            };

            dlg.ShowDialog();
            return acepto;
        }

        /// <summary>
        /// Fija la duración estimada de la operación en curso (reinicia el
        /// avance, muestra la barra y arranca el reloj). Se llama al arrancar
        /// cada fase real de escaneo (en oficio, cada pasada).
        /// </summary>
        private void ProgresoEsperado(double segundos)
        {
            _segundosEsperados = Math.Max(2, segundos);
            _inicioProgreso = DateTime.Now;
            _progreso.Value = 0;
            _progreso.Visibility = Visibility.Visible;
            _timerProgreso.Start();
        }

        /// <summary>
        /// Avance de la barra: proporción transcurrido/estimado, tope 95 % hasta
        /// que la operación termina de verdad (entonces salta a 100 %).
        /// </summary>
        private void AvanzarProgresoEstimado()
        {
            if (!_ocupado) return;
            double frac = (DateTime.Now - _inicioProgreso).TotalSeconds / _segundosEsperados;
            double pct = Math.Min(95, 100.0 * frac);
            if (pct > _progreso.Value) _progreso.Value = pct;
        }

        /// <summary>Oculta y detiene la barra mientras hay una pausa guiada
        /// (diálogos del modo oficio): no debe avanzar si no se está escaneando.</summary>
        private void PausarProgreso()
        {
            _timerProgreso.Stop();
            _progreso.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Duración estimada de un escaneo (clic → imagen lista), calibrada con
        /// el DCP-T520W real sobre la cama completa: ≈6,8 s a 100 dpi, ≈12 s a
        /// 300 dpi y ≈150 s a 1200 dpi. Los datos crecen con el cuadrado del dpi
        /// (a 1200 dpi una página a color son ~430 MB crudos), por eso la curva
        /// es cuadrática, no lineal. Se escala por la altura física escaneada.
        /// </summary>
        private static double EstimarSegundosEscaneo(int dpi, double anchoPulg, double altoPulg)
        {
            double baseSeg = 7.67 - 0.0203 * dpi + 0.0001157 * dpi * dpi;
            return 0.6 + altoPulg / 11.69 * Math.Max(2.0, baseSeg);
        }

        #endregion
    }
}
