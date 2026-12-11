using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PrintLabScan.Core;

namespace PrintLabScan.UI
{
    /// <summary>
    /// Lienzo de vista previa con rectángulo de recorte manipulable:
    /// 8 tiradores (esquinas y bordes) para ajustar, arrastrar el BORDE VERDE
    /// para mover el área, arrastrar en cualquier otro lado con la IZQUIERDA =
    /// desplazar la página (mano), DERECHO = dibujar un área nueva,
    /// rueda = zoom. El área se expresa en coordenadas normalizadas (0..1).
    /// </summary>
    public class CropCanvas : Grid
    {
        private readonly Image _imagen;
        private readonly Canvas _overlay;
        private readonly Rectangle _borde;
        private readonly Rectangle _fondoTapa;
        private readonly Rectangle[] _tiradores = new Rectangle[8];

        private BitmapSource _bitmap;
        private NormRect _area = NormRect.Full;
        private double _zoom = 1.0;

        private const double TamanioTirador = 10;

        private enum ModoArrastre { Ninguno, Mover, Nueva, Tirador, Pan }
        private ModoArrastre _modo = ModoArrastre.Ninguno;
        private int _tiradorActivo = -1;
        private Point _inicio;
        private NormRect _areaInicio;
        private Point _puntoPan;
        private Point _offsetPan;

        /// <summary>ScrollViewer que contiene el lienzo (para desplazar la página).</summary>
        public ScrollViewer ScrollPadre { get; set; }

        /// <summary>Se dispara al cambiar el área (normalizada).</summary>
        public event Action<NormRect> CambioArea;

        /// <summary>Área de escaneo activa (0..1).</summary>
        public NormRect Area
        {
            get => _area;
            set
            {
                _area = value;
                _area.Clamp();
                Redibujar();
            }
        }

        public double Zoom
        {
            get => _zoom;
            set
            {
                _zoom = Math.Max(0.05, Math.Min(8, value));
                ActualizarTamano();
            }
        }

        public CropCanvas()
        {
            Background = Brushes.Transparent;
            ClipToBounds = true;

            _imagen = new Image
            {
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true
            };

            _fondoTapa = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(110, 20, 20, 20)),
                IsHitTestVisible = false
            };

            _borde = new Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0, 200, 120)),
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                Cursor = Cursors.SizeAll
            };

            _overlay = new Canvas
            {
                IsHitTestVisible = true,
                Background = Brushes.Transparent,
                Visibility = Visibility.Collapsed
            };

            _overlay.Children.Add(_fondoTapa);
            _overlay.Children.Add(_borde);
            for (int i = 0; i < 8; i++)
            {
                _tiradores[i] = new Rectangle
                {
                    Width = TamanioTirador,
                    Height = TamanioTirador,
                    Fill = Brushes.White,
                    Stroke = new SolidColorBrush(Color.FromRgb(0, 140, 90)),
                    StrokeThickness = 1.5
                };
                _overlay.Children.Add(_tiradores[i]);
            }

            Children.Add(_imagen);
            Children.Add(_overlay);

            MouseLeftButtonDown += AlPresionar;
            MouseRightButtonDown += AlPresionarDerecho;
            MouseMove += AlMover;
            MouseLeftButtonUp += AlSoltar;
            MouseRightButtonUp += AlSoltar;
            MouseWheel += AlRueda;
            Cursor = Cursors.Hand; // mano: arrastrar afuera del recuadro desplaza la página
        }

        public void MostrarImagen(BitmapSource bmp)
        {
            _bitmap = bmp;
            _imagen.Source = bmp;
            ActualizarTamano();
        }

        public void ReiniciarArea()
        {
            Area = NormRect.Full;
            CambioArea?.Invoke(_area);
        }

        private Size TamanoImagenNatural
        {
            get
            {
                if (_bitmap == null) return new Size(800, 600);
                return new Size(_bitmap.PixelWidth, _bitmap.PixelHeight);
            }
        }

        private void ActualizarTamano()
        {
            var natural = TamanoImagenNatural;
            double w = natural.Width * _zoom;
            double h = natural.Height * _zoom;
            _imagen.Width = w;
            _imagen.Height = h;
            _imagen.Measure(new Size(w, h));
            _overlay.Width = w;
            _overlay.Height = h;
            Width = w;
            Height = h;
            Redibujar();
        }

        private void Redibujar()
        {
            double w = _overlay.Width;
            double h = _overlay.Height;
            if (w <= 0 || h <= 0)
            {
                _overlay.Visibility = Visibility.Collapsed;
                return;
            }
            _overlay.Visibility = Visibility.Visible;

            double x = _area.X * w, y = _area.Y * h;
            double cw = _area.W * w, ch = _area.H * h;

            // Tapa oscurecida: un solo rect con la forma de marco (4 rects).
            // Usamos el rect grande + 4 recortes: más simple, tapa total con hueco vía geometría.
            var geo = Geometry.Combine(
                new RectangleGeometry(new Rect(0, 0, w, h)),
                new RectangleGeometry(new Rect(x, y, cw, ch)),
                GeometryCombineMode.Exclude, null);
            _fondoTapa.Fill = new SolidColorBrush(Color.FromArgb(110, 20, 20, 20));
            _fondoTapa.Width = w;
            _fondoTapa.Height = h;
            _fondoTapa.Clip = geo;

            Canvas.SetLeft(_borde, x);
            Canvas.SetTop(_borde, y);
            _borde.Width = cw;
            _borde.Height = ch;

            PosicionarTirador(0, x, y, Cursors.ScrollNW);                              // NO
            PosicionarTirador(1, x + cw / 2 - TamanioTirador / 2, y, Cursors.SizeNS); // N
            PosicionarTirador(2, x + cw - TamanioTirador, y, Cursors.ScrollNE);        // NE
            PosicionarTirador(3, x + cw - TamanioTirador, y + ch / 2 - TamanioTirador / 2, Cursors.SizeWE); // E
            PosicionarTirador(4, x + cw - TamanioTirador, y + ch - TamanioTirador, Cursors.ScrollSE); // SE
            PosicionarTirador(5, x + cw / 2 - TamanioTirador / 2, y + ch - TamanioTirador, Cursors.SizeNS); // S
            PosicionarTirador(6, x, y + ch - TamanioTirador, Cursors.ScrollSW);        // SO
            PosicionarTirador(7, x, y + ch / 2 - TamanioTirador / 2, Cursors.SizeWE); // O
        }

        private void PosicionarTirador(int i, double x, double y, Cursor cursor)
        {
            var r = _tiradores[i];
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            r.Cursor = cursor;
        }

        private int TiradorEn(Point p)
        {
            for (int i = 0; i < 8; i++)
            {
                double x = Canvas.GetLeft(_tiradores[i]);
                double y = Canvas.GetTop(_tiradores[i]);
                var rect = new Rect(x - 3, y - 3, TamanioTirador + 6, TamanioTirador + 6);
                if (rect.Contains(p)) return i;
            }
            return -1;
        }

        private void AlPresionar(object sender, MouseButtonEventArgs e)
        {
            var p = e.GetPosition(_overlay);
            Focus();
            CaptureMouse();
            _inicio = p;

            int t = TiradorEn(p);
            if (t >= 0)
            {
                _modo = ModoArrastre.Tirador;
                _tiradorActivo = t;
                _areaInicio = _area;
            }
            else if (EnBordeRect(p))
            {
                // Sobre el borde verde del área: mover el rectángulo.
                _modo = ModoArrastre.Mover;
                _areaInicio = _area;
            }
            else
            {
                // Desplazar la página (mano), también dentro del área:
                // conserva el área de recorte.
                var padre = ScrollPadre;
                _modo = ModoArrastre.Pan;
                _puntoPan = padre != null ? e.GetPosition(padre) : e.GetPosition(this);
                _offsetPan = padre != null
                    ? new Point(padre.HorizontalOffset, padre.VerticalOffset)
                    : new Point();
            }
            e.Handled = true;
        }

        /// <summary>Indica si el punto cae sobre el borde del área (banda de
        /// ~10 px, sin contar los tiradores) para mover el rectángulo.</summary>
        private bool EnBordeRect(Point p)
        {
            if (_overlay.Width <= 0 || _overlay.Height <= 0) return false;
            const double banda = 10;
            double x = _area.X * _overlay.Width, y = _area.Y * _overlay.Height;
            double cw = _area.W * _overlay.Width, ch = _area.H * _overlay.Height;
            var exterior = new Rect(x - banda, y - banda, cw + 2 * banda, ch + 2 * banda);
            var interior = new Rect(x + banda, y + banda, Math.Max(0, cw - 2 * banda), Math.Max(0, ch - 2 * banda));
            return exterior.Contains(p) && !interior.Contains(p);
        }

        /// <summary>Botón derecho: dibujar un área nueva desde ese punto.</summary>
        private void AlPresionarDerecho(object sender, MouseButtonEventArgs e)
        {
            var p = e.GetPosition(_overlay);
            Focus();
            CaptureMouse();
            _inicio = p;
            _modo = ModoArrastre.Nueva;
            _area = new NormRect(p.X / _overlay.Width, p.Y / _overlay.Height, 0, 0);
            Redibujar();
            e.Handled = true;
        }

        private void AlMover(object sender, MouseEventArgs e)
        {
            if (_modo == ModoArrastre.Ninguno)
            {
                // Cursor según la zona: mano para desplazar, flechas sobre el
                // borde del área; los tiradores tienen su propio cursor.
                var ph = e.GetPosition(_overlay);
                if (_overlay.Width > 0 && TiradorEn(ph) < 0)
                    Cursor = EnBordeRect(ph) ? Cursors.SizeAll : Cursors.Hand;
                return;
            }
            if (e.LeftButton != MouseButtonState.Pressed && e.RightButton != MouseButtonState.Pressed)
            { TerminarArrastre(); return; }
            var p = e.GetPosition(_overlay);
            double w = _overlay.Width, h = _overlay.Height;

            switch (_modo)
            {
                case ModoArrastre.Pan:
                    {
                        // Desplazar la página: opone el movimiento del mouse al scroll.
                        var padre = ScrollPadre;
                        if (padre != null)
                        {
                            var pActual = e.GetPosition(padre);
                            padre.ScrollToHorizontalOffset(_offsetPan.X - (pActual.X - _puntoPan.X));
                            padre.ScrollToVerticalOffset(_offsetPan.Y - (pActual.Y - _puntoPan.Y));
                        }
                        break;
                    }
                case ModoArrastre.Mover:
                    {
                        double dx = (p.X - _inicio.X) / w;
                        double dy = (p.Y - _inicio.Y) / h;
                        _area.X = Math.Max(0, Math.Min(1 - _areaInicio.W, _areaInicio.X + dx));
                        _area.Y = Math.Max(0, Math.Min(1 - _areaInicio.H, _areaInicio.Y + dy));
                        Redibujar();
                        break;
                    }
                case ModoArrastre.Nueva:
                    {
                        double x1 = Math.Min(_inicio.X, p.X) / w;
                        double y1 = Math.Min(_inicio.Y, p.Y) / h;
                        double x2 = Math.Max(_inicio.X, p.X) / w;
                        double y2 = Math.Max(_inicio.Y, p.Y) / h;
                        _area = new NormRect(x1, y1, x2 - x1, y2 - y1);
                        Redibujar();
                        break;
                    }
                case ModoArrastre.Tirador:
                    {
                        double x = _inicio.X, y = _inicio.Y;
                        double ex = _areaInicio.X + _areaInicio.W, ey = _areaInicio.Y + _areaInicio.H;
                        double px = p.X / w, py = p.Y / h;
                        double izq = _areaInicio.X, der = ex, sup = _areaInicio.Y, inf = ey;

                        switch (_tiradorActivo)
                        {
                            case 0: izq = Math.Min(px, der - 0.02); sup = Math.Min(py, inf - 0.02); break;
                            case 1: sup = Math.Min(py, inf - 0.02); break;
                            case 2: der = Math.Max(px, izq + 0.02); sup = Math.Min(py, inf - 0.02); break;
                            case 3: der = Math.Max(px, izq + 0.02); break;
                            case 4: der = Math.Max(px, izq + 0.02); inf = Math.Max(py, sup + 0.02); break;
                            case 5: inf = Math.Max(py, sup + 0.02); break;
                            case 6: izq = Math.Min(px, der - 0.02); inf = Math.Max(py, sup + 0.02); break;
                            case 7: izq = Math.Min(px, der - 0.02); break;
                        }
                        _area = new NormRect(izq, sup, der - izq, inf - sup);
                        Redibujar();
                        break;
                    }
            }
            e.Handled = true;
        }

        private void AlSoltar(object sender, MouseButtonEventArgs e)
        {
            if (_modo != ModoArrastre.Ninguno)
            {
                TerminarArrastre();
                e.Handled = true;
            }
        }

        private void TerminarArrastre()
        {
            if (_modo == ModoArrastre.Pan)
            {
                // El desplazamiento no cambia el área: no notificar.
                _modo = ModoArrastre.Ninguno;
                _tiradorActivo = -1;
                ReleaseMouseCapture();
                return;
            }
            _area.Clamp();
            _modo = ModoArrastre.Ninguno;
            _tiradorActivo = -1;
            ReleaseMouseCapture();
            Redibujar();
            CambioArea?.Invoke(_area);
        }

        private void AlRueda(object sender, MouseWheelEventArgs e)
        {
            double factor = e.Delta > 0 ? 1.15 : 1 / 1.15;
            double nueva = Math.Max(0.05, Math.Min(8, _zoom * factor));
            if (Math.Abs(nueva - _zoom) < 1e-9) { e.Handled = true; return; }

            // Punto del mouse: relativo al contenido (coordenadas de imagen)
            // y relativo al viewport del ScrollViewer (para anclar el zoom).
            Point pContenido = e.GetPosition(this);
            double ix = pContenido.X / _zoom;
            double iy = pContenido.Y / _zoom;

            var scroll = BuscarScrollViewer(this);
            Point pViewport = pContenido;
            if (scroll != null) pViewport = e.GetPosition(scroll);

            Zoom = nueva;

            if (scroll != null)
            {
                // Después del cambio de zoom, la misma coordenada de imagen debe
                // quedar bajo el puntero: offset = imagen*zoom - punto_en_viewport.
                double ox = Math.Max(0, ix * _zoom - pViewport.X);
                double oy = Math.Max(0, iy * _zoom - pViewport.Y);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    scroll.ScrollToHorizontalOffset(ox);
                    scroll.ScrollToVerticalOffset(oy);
                }), System.Windows.Threading.DispatcherPriority.Render);
            }
            e.Handled = true;
        }

        private static ScrollViewer BuscarScrollViewer(DependencyObject d)
        {
            while (d != null)
            {
                var padre = VisualTreeHelper.GetParent(d);
                if (padre is ScrollViewer sv) return sv;
                d = padre;
            }
            return null;
        }
    }
}
