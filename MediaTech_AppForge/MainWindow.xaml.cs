using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using MediaTech_AppForge.Services;
using MediaTech_AppForge.Views;

namespace MediaTech_AppForge
{
    public partial class MainWindow : Window
    {
        private RadioButton? _current;
        private bool _isFullscreen;
        private bool _dragPending;
        private bool _didDrag;        // le dernier appui a-t-il servi à glisser (pour ne pas le prendre pour un double-clic)
        private readonly DispatcherTimer _dragTimer = new() { Interval = TimeSpan.FromMilliseconds(8) };
        private double _grabOffsetXPx, _grabOffsetYPx;
        private const double DragZoneHeight = 64;

        public MainWindow()
        {
            InitializeComponent();
            _dragTimer.Tick += DragTimer_Tick;
            UpdateForWindowState();
            SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(this)).AddHook(WndProc);

            Navigator.Handler = page => MainContent.Content = page;
            Session.Changed += RefreshSession;
            Closed += (_, _) =>
            {
                Navigator.Handler = null;
                Session.Changed -= RefreshSession;
            };

            RefreshSession();
            SelectNav(NavCatalogue);
        }

        // ---------------------------------------------------------------
        // FENÊTRE : démarre agrandie (XAML), sans barre de titre, boutons maison.
        // F11 ou Alt+Entrée : vrai plein écran (barre des tâches masquée) et retour. Échap : retour.
        // ---------------------------------------------------------------
        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            if (_isFullscreen) ExitFullscreen();
            else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        // Glisser la fenêtre par le haut (64 px) ; double-clic = agrandir / restaurer.
        // Les contrôles interactifs (boutons, champs de saisie...) gardent leur clic.
        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isFullscreen) return;
            if (e.GetPosition(this).Y > DragZoneHeight) return;
            if (IsInteractive(e.OriginalSource as DependencyObject)) return;

            // Deux glissers rapprochés comptent pour un "double-clic" côté Windows :
            // on ne bascule agrandir/restaurer que si le clic précédent n'a pas servi à glisser.
            if (e.ClickCount == 2 && !_didDrag)
            {
                Maximize_Click(sender, e);
                e.Handled = true;
                return;
            }

            _didDrag = false;
            _dragPending = true; // le déplacement démarre au premier mouvement de souris
        }

        private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragPending) return;

            if (!IsLeftButtonDown())
            {
                _dragPending = false;
                return;
            }

            _dragPending = false;
            _didDrag = true;

            if (WindowState != WindowState.Maximized)
            {
                // Fenêtre normale : déplacement natif (avec ancrage aux bords de l'écran)
                try { DragMove(); } catch (InvalidOperationException) { }
                return;
            }

            // Fenêtre agrandie : on la restaure sous le curseur puis on la suit en interrogeant
            // directement la position du curseur (pas de dépendance aux évènements souris ni à la capture).
            var posInWindow = e.GetPosition(this);
            var dpi = VisualTreeHelper.GetDpi(this);
            double ratio = ActualWidth > 0 ? posInWindow.X / ActualWidth : 0.5;

            _grabOffsetXPx = ratio * RestoreBounds.Width * dpi.DpiScaleX;
            _grabOffsetYPx = Math.Min(posInWindow.Y, DragZoneHeight) * dpi.DpiScaleY;

            WindowState = WindowState.Normal;
            _dragTimer.Start();
            DragTimer_Tick(null, EventArgs.Empty); // placement immédiat, sans attendre le premier tick
        }

        private void DragTimer_Tick(object? sender, EventArgs e)
        {
            if (!IsLeftButtonDown())
            {
                _dragTimer.Stop();

                // Lâcher tout en haut de l'écran : on réagrandit la fenêtre (comme sous Windows)
                if (GetCursorPos(out var end) && end.y <= 0)
                    WindowState = WindowState.Maximized;
                return;
            }

            if (GetCursorPos(out var cursor))
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                SetWindowPos(hwnd, IntPtr.Zero,
                    (int)(cursor.x - _grabOffsetXPx), (int)(cursor.y - _grabOffsetYPx),
                    0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
        }

        private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _dragPending = false;

        private static bool IsInteractive(DependencyObject? element)
        {
            while (element != null)
            {
                if (element is System.Windows.Controls.Primitives.ButtonBase
                    || element is System.Windows.Controls.Primitives.TextBoxBase
                    || element is System.Windows.Controls.Primitives.ScrollBar
                    || element is ComboBox
                    || element is Slider)
                    return true;

                element = element is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        // Met à jour l'icône du bouton agrandir / restaurer et la bordure de redimensionnement
        private void Window_StateChanged(object? sender, EventArgs e) => UpdateForWindowState();

        private void UpdateForWindowState()
        {
            bool max = WindowState == WindowState.Maximized;

            MaxButton.Content = max ? "\uE923" : "\uE922"; // restaurer / agrandir
            MaxButton.ToolTip = max ? "Restaurer" : "Agrandir";

            // Une fenêtre agrandie ne se redimensionne pas : sinon les premiers pixels du haut et des côtés
            // sont pris pour une bordure de redimensionnement et le clic n'arrive jamais à l'application.
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null)
                chrome.ResizeBorderThickness = max ? new Thickness(0) : new Thickness(6);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Avec Alt enfoncé, WPF envoie Key.System et la vraie touche est dans SystemKey
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.F11 ||
                (key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)))
            {
                if (_isFullscreen) ExitFullscreen(); else EnterFullscreen();
                e.Handled = true;
            }
            else if (key == Key.Escape && _isFullscreen)
            {
                ExitFullscreen();
                e.Handled = true;
            }
        }

        // Recouvre tout l'écran, barre des tâches comprise.
        private void EnterFullscreen()
        {
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            MinWidth = 0;
            MinHeight = 0;

            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;

            _isFullscreen = true;
        }

        private void ExitFullscreen()
        {
            Topmost = false;
            ResizeMode = ResizeMode.CanResize;
            MinWidth = 940;
            MinHeight = 500;
            WindowState = WindowState.Maximized;

            _isFullscreen = false;
        }

        // ---------------------------------------------------------------
        // MAXIMISATION : limiter la fenêtre à la zone de travail (barre des tâches visible)
        // ---------------------------------------------------------------
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int MONITOR_DEFAULTTONEAREST = 2;

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_GETMINMAXINFO)
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);

                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        // Position/taille relatives au moniteur : zone de travail = écran moins barre des tâches
                        mmi.ptMaxPosition.x = info.rcWork.left - info.rcMonitor.left;
                        mmi.ptMaxPosition.y = info.rcWork.top - info.rcMonitor.top;
                        mmi.ptMaxSize.x = info.rcWork.right - info.rcWork.left;
                        mmi.ptMaxSize.y = info.rcWork.bottom - info.rcWork.top;
                        Marshal.StructureToPtr(mmi, lParam, true);
                    }
                }
            }
            return IntPtr.Zero; // handled reste false : WPF applique ensuite MinWidth / MinHeight
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static bool IsLeftButtonDown() => (GetAsyncKeyState(0x01) & 0x8000) != 0; // VK_LBUTTON

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left; public int top; public int right; public int bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        // ---------------------------------------------------------------
        // NAVIGATION
        // ---------------------------------------------------------------

        // Click (et non Checked) : recliquer sur "Catalogue" depuis une liste ou une fiche revient à l'accueil du catalogue.
        private void Nav_Click(object sender, RoutedEventArgs e) => ShowPage((RadioButton)sender);

        private void SelectNav(RadioButton nav)
        {
            nav.IsChecked = true;
            ShowPage(nav);
        }

        private void ShowPage(RadioButton nav)
        {
            _current = nav;
            bool guest = !Session.IsLoggedIn;

            MainContent.Content = nav.Name switch
            {
                nameof(NavCatalogue) => new CatalogueView(),
                nameof(NavEmprunts) when guest => Locked("Mes emprunts"),
                nameof(NavNotifications) when guest => Locked("Notifications"),
                nameof(NavEmprunts) => new MesEmpruntsView(),
                nameof(NavNotifications) => new NotificationsView(),
                nameof(NavGestion) => new GestionView(),
                _ => new AccueilView(),
            };
        }

        private static PlaceholderView Locked(string title)
            => new(title, "Connectez-vous pour accéder à cette section. En mode invité, vous pouvez consulter le catalogue.", showLogin: true);

        // ---------------------------------------------------------------
        // SESSION
        // ---------------------------------------------------------------
        private void RefreshSession()
        {
            bool logged = Session.IsLoggedIn;

            GuestPanel.Visibility = logged ? Visibility.Collapsed : Visibility.Visible;
            UserPanel.Visibility = logged ? Visibility.Visible : Visibility.Collapsed;

            var adminVis = Session.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
            AdminHeader.Visibility = adminVis;
            NavGestion.Visibility = adminVis;

            if (logged)
            {
                var name = Session.CurrentUser!.Username;
                UserNameText.Text = name;
                UserRoleText.Text = Session.IsAdmin ? "Administrateur" : "Membre";
                AvatarInitial.Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?";
            }

            if (_current == null) return; // premier appel, avant la navigation initiale

            if (_current == NavGestion && !Session.IsAdmin)
                SelectNav(NavCatalogue);
            else if (_current == NavEmprunts || _current == NavNotifications || _current == NavGestion)
                ShowPage(_current); // pages dépendantes de la session : on les réévalue
            // Catalogue / Accueil : on ne touche pas à la page affichée (fiche ouverte, recherche en cours...).
        }

        private void Login_Click(object sender, RoutedEventArgs e)
            => new LoginWindow { Owner = this }.ShowDialog();

        private void Logout_Click(object sender, RoutedEventArgs e)
            => Session.SignOut();
    }
}