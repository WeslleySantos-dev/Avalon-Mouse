using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Globalization;

namespace AvalonMouse;

public partial class MainWindow : Window
{
    private sealed record ButtonFunction(string Name, byte Action);
    private sealed record PhysicalButton(int Slot, string Name);

    private static readonly IBrush Accent = Brush("#FFAE00");
    private static readonly IBrush CardBackground = Brush("#282B2E");
    private static readonly IBrush TextForeground = Brush("#F0F0F0");
    private static readonly IBrush Muted = Brush("#A2A5A7");
    private static readonly PhysicalButton[] PhysicalButtons =
    [
        new(1, "Clique esquerdo"),
        new(2, "Clique direito"),
        new(3, "Clique do meio"),
        new(7, "Avançar"),
        new(8, "Voltar"),
        new(5, "DPI+"),
        new(6, "DPI-"),
    ];
    private static readonly ButtonFunction[] ButtonFunctions =
    [
        new("Clique esquerdo", MacMouseDevice.LeftClickAction),
        new("Clique direito", MacMouseDevice.RightClickAction),
        new("Clique do meio", MacMouseDevice.MiddleClickAction),
        new("Avançar", MacMouseDevice.ForwardAction),
        new("Voltar", MacMouseDevice.BackAction),
        new("Clique duplo", MacMouseDevice.DoubleClickAction),
        new("Rolar para cima", MacMouseDevice.ScrollUpAction),
        new("Rolar para baixo", MacMouseDevice.ScrollDownAction),
        new("Mira", MacMouseDevice.EasyAimAction),
        new("Ciclo de DPI", MacMouseDevice.DpiCycleAction),
        new("DPI+", MacMouseDevice.DpiPlusAction),
        new("DPI-", MacMouseDevice.DpiMinusAction),
        new("Desativar", MacMouseDevice.DisabledAction),
    ];
    private static Bitmap? _mouseBitmap;

    private readonly List<Button> _navigationButtons;
    private readonly ContentControl _pageHost;
    private readonly ContentControl _devicePickerHost;
    private readonly Grid _mainShell;
    private readonly List<MacMouseDevice> _devices = [];
    private readonly List<Border> _dpiCards = [];
    private readonly DispatcherTimer _batterySettleTimer;
    private TextBlock? _deviceStatus;
    private StackPanel? _deviceCards;
    private TextBlock? _dpiStatus;
    private TextBlock? _mappingStatus;
    private Button? _applyDpiButton;
    private MacMouseDevice? _mouse;
    private MouseDpiSettings? _dpiSettings;
    private int? _pendingBatteryPercent;
    private bool _batterySettled;
    private bool _updatingDpiControls;

    public MainWindow()
    {
        InitializeComponent();
        _pageHost = this.FindControl<ContentControl>("PageHost")!;
        _devicePickerHost = this.FindControl<ContentControl>("DevicePickerHost")!;
        _mainShell = this.FindControl<Grid>("MainShell")!;
        _batterySettleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5),
        };
        _batterySettleTimer.Tick += (_, _) =>
        {
            _batterySettleTimer.Stop();
            _batterySettled = true;
            UpdateBatteryIndicator(_pendingBatteryPercent);
        };
        _navigationButtons =
        [
            this.FindControl<Button>("NavMapping")!,
            this.FindControl<Button>("NavDpi")!,
            this.FindControl<Button>("NavPerformance")!,
            this.FindControl<Button>("NavParameters")!,
            this.FindControl<Button>("NavProfiles")!,
        ];

        ShowDevicePicker();
        Closed += (_, _) => ReleaseDevices();
        _ = RefreshDevicesAsync();
    }

    private void NavigateDevices(object? sender, RoutedEventArgs e) =>
        _ = ShowDevicePickerAsync();

    private void NavigateDpi(object? sender, RoutedEventArgs e) =>
        Navigate(BuildDpiPage, (Button)sender!);

    private void NavigateMapping(object? sender, RoutedEventArgs e) =>
        Navigate(BuildMappingPage, (Button)sender!);

    private void NavigatePerformance(object? sender, RoutedEventArgs e) =>
        Navigate(BuildPerformancePage, (Button)sender!);

    private void NavigateParameters(object? sender, RoutedEventArgs e) =>
        Navigate(BuildParametersPage, (Button)sender!);

    private void NavigateProfiles(object? sender, RoutedEventArgs e) =>
        Navigate(BuildProfilesPage, (Button)sender!);

    private void ShowDevicePicker()
    {
        _mainShell.IsVisible = false;
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("54,*"),
            Background = Brush("#151719"),
        };
        var banner = new Border
        {
            Background = Brush("#202224"),
            BorderBrush = Brush("#343638"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 0),
            Child = Heading("Driver de mouse e teclado Attack Shark", 15, accent: true),
        };
        banner.Child.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(banner);

        var body = new StackPanel
        {
            Width = 540,
            MaxWidth = 540,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 16,
        };
        body.Children.Add(Heading("Meus dispositivos", 30, accent: true));
        _deviceCards = new StackPanel { Spacing = 12 };
        body.Children.Add(_deviceCards);

        var refresh = ActionButton("＋  Atualizar dispositivos", primary: true);
        refresh.HorizontalAlignment = HorizontalAlignment.Center;
        refresh.Click += async (_, _) => await RefreshDevicesAsync();
        body.Children.Add(refresh);

        _deviceStatus = Label("Procurando mouse Attack Shark...", 13, Accent);
        _deviceStatus.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(_deviceStatus);
        var hint = Label(
            "Conecte o receptor 2.4G ou o cabo USB-C. A interface de configuração do mouse será identificada automaticamente.",
            12,
            Muted);
        hint.TextAlignment = TextAlignment.Center;
        body.Children.Add(hint);

        Grid.SetRow(body, 1);
        root.Children.Add(body);
        _devicePickerHost.Content = root;
    }

    private async Task ShowDevicePickerAsync()
    {
        if (_mouse is not null)
        {
            _mouse.BatteryLevelChanged -= OnBatteryLevelChanged;
            _mouse.DpiStageChanged -= OnDpiStageChanged;
            _mouse.Dispose();
        }

        _mouse = null;
        _dpiSettings = null;
        this.FindControl<Border>("BatteryStatus")!.IsVisible = false;
        ResetBatteryReading();
        foreach (var device in _devices)
        {
            device.Dispose();
        }

        _devices.Clear();
        ShowDevicePicker();
        await RefreshDevicesAsync();
    }

    private async Task RefreshDevicesAsync()
    {
        if (_deviceStatus is null || _deviceCards is null)
        {
            return;
        }

        foreach (var device in _devices)
        {
            device.Dispose();
        }

        _devices.Clear();
        _deviceCards.Children.Clear();
        _deviceStatus.Text = "Procurando interfaces de configuração...";
        _deviceStatus.Foreground = Accent;
        try
        {
            var devices = await Task.Run(MacMouseDevice.Enumerate);
            _devices.AddRange(devices);
            if (_devices.Count == 0)
            {
                _deviceStatus.Text =
                    "Nenhum Attack Shark compatível encontrado. Conecte o mouse e tente novamente.";
                _deviceStatus.Foreground = Muted;
                return;
            }

            foreach (var device in _devices)
            {
                _deviceCards.Children.Add(BuildDeviceCard(device));
            }

            _deviceStatus.Text = $"{_devices.Count} interface(s) de configuração encontrada(s).";
        }
        catch (Exception exception)
        {
            _deviceStatus.Text = $"Falha ao procurar o mouse: {exception.Message}";
            _deviceStatus.Foreground = Brush("#FF7474");
        }
    }

    private Button BuildDeviceCard(MacMouseDevice device)
    {
        var details = new StackPanel
        {
            Spacing = 9,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Heading(device.Name, 20),
                Label($"{device.Connection} · Attack Shark · {device.ProductId:X4}",
                    12, Muted),
                Label("Clique para configurar", 12, Accent),
            },
        };
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("140,*"),
            ColumnSpacing = 18,
            Children =
            {
                new Image
                {
                    Source = MouseImage,
                    Width = 105,
                    Height = 145,
                    Stretch = Avalonia.Media.Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                details,
            },
        };
        Grid.SetColumn(details, 1);
        var button = new Button
        {
            Content = Card(content, padding: 18),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        button.Click += async (_, _) => await ConnectDeviceAsync(device);
        return button;
    }

    private async Task ConnectDeviceAsync(MacMouseDevice device)
    {
        if (_deviceStatus is null)
        {
            return;
        }

        _deviceStatus.Text = $"Conectando a {device.Name} e lendo a DPI...";
        _deviceStatus.Foreground = Accent;
        this.FindControl<Border>("BatteryStatus")!.IsVisible = false;
        ResetBatteryReading();
        device.BatteryLevelChanged += OnBatteryLevelChanged;
        device.DpiStageChanged += OnDpiStageChanged;
        try
        {
            var settings = await Task.Run(() =>
            {
                device.Open();
                return device.ReadDpi();
            });

            _mouse = device;
            _dpiSettings = settings;
            foreach (var otherDevice in _devices.Where(other => other != device))
            {
                otherDevice.Dispose();
            }

            _devices.Clear();
            this.FindControl<TextBlock>("ConnectedDeviceLabel")!.Text =
                $"{device.Name} · {device.Connection}";
            this.FindControl<Button>("SidebarDeviceButton")!.Content =
                $"{device.Name}                              ›";
            this.FindControl<TextBlock>("SidebarConnectionLabel")!.Text =
                $"◉  {device.Connection}";
            this.FindControl<TextBlock>("ConnectionTypeLabel")!.Text = "●  Conectado";
            Navigate(BuildDpiPage, this.FindControl<Button>("NavDpi")!);
            this.FindControl<Border>("BatteryStatus")!.IsVisible = device.IsWireless;
            UpdateBatteryIndicator(_batterySettled ? device.BatteryPercent : null);
        }
        catch (Exception exception)
        {
            device.BatteryLevelChanged -= OnBatteryLevelChanged;
            device.DpiStageChanged -= OnDpiStageChanged;
            device.Close();
            ResetBatteryReading();
            _deviceStatus.Text = $"Não foi possível conectar: {exception.Message}";
            _deviceStatus.Foreground = Brush("#FF7474");
        }
    }

    private void ReleaseDevices()
    {
        if (_mouse is not null)
        {
            _mouse.BatteryLevelChanged -= OnBatteryLevelChanged;
            _mouse.DpiStageChanged -= OnDpiStageChanged;
            _mouse.Dispose();
        }

        _mouse = null;
        _batterySettleTimer.Stop();
        foreach (var device in _devices)
        {
            device.Dispose();
        }

        _devices.Clear();
    }

    private void OnBatteryLevelChanged(int percent) =>
        Dispatcher.UIThread.Post(() =>
        {
            _pendingBatteryPercent = percent;
            if (_batterySettled)
            {
                UpdateBatteryIndicator(percent);
            }
            else if (!_batterySettleTimer.IsEnabled)
            {
                _batterySettleTimer.Start();
            }
        });

    private void OnDpiStageChanged(int stage) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_dpiSettings is null || stage is < 1 or > 6)
            {
                return;
            }

            _dpiSettings.SelectStage(stage);
            SetSelectedDpiCard(stage);
            if (_dpiStatus is not null)
            {
                _dpiStatus.Text =
                    $"O mouse selecionou o nível {stage} ({_dpiSettings.GetStageDpi(stage)} DPI).";
                _dpiStatus.Foreground = Muted;
            }
        });

    private void ResetBatteryReading()
    {
        _batterySettleTimer.Stop();
        _pendingBatteryPercent = null;
        _batterySettled = false;
        UpdateBatteryIndicator(null);
    }

    private void UpdateBatteryIndicator(int? percent)
    {
        var label = this.FindControl<TextBlock>("BatteryStatusLabel")!;
        var fill = this.FindControl<Border>("BatteryLevelFill")!;
        if (percent is not int level)
        {
            label.Text = "--%";
            fill.Width = 0;
            fill.Background = Muted;
            return;
        }

        label.Text = $"{level}%";
        fill.Width = 11 * level / 100.0;
        fill.Background = level <= 20 ? Brush("#FF7474") : Brush("#65CC70");
    }

    private void Navigate(Func<Control> pageFactory, Button selected)
    {
        foreach (var button in _navigationButtons)
        {
            button.Classes.Remove("active");
        }

        selected.Classes.Add("active");
        _devicePickerHost.Content = null;
        _mainShell.IsVisible = true;
        _pageHost.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = pageFactory(),
        };
    }

    private Control BuildDpiPage()
    {
        _dpiCards.Clear();
        var settings = _dpiSettings
            ?? throw new InvalidOperationException("As configurações DPI ainda não foram lidas.");
        var page = NewPage("Configurações de DPI",
            "Cada cartão define um nível e sua cor. Clique no seletor de cor do cartão; Aplicar os 6 níveis grava as alterações no mouse.");
        var apply = ActionButton("Aplicar os 6 níveis", primary: true);
        _applyDpiButton = apply;
        apply.Click += async (_, _) => await ApplyAllDpiStagesAsync();
        page.Children.Add(ActionRow(
            ActionButton("⟳  Redefinir níveis de DPI"),
            apply));
        _dpiStatus = Label("Configurações lidas do mouse.", 12, Muted);
        page.Children.Add(_dpiStatus);

        var stages = new Grid { RowSpacing = 14, ColumnSpacing = 14 };
        AddStarColumns(stages, 2);
        AddAutoRows(stages, 3);
        for (var index = 0; index < 6; index++)
        {
            var card = BuildDpiCard(index + 1, settings);
            Grid.SetRow(card, index / 2);
            Grid.SetColumn(card, index % 2);
            stages.Children.Add(card);
        }

        page.Children.Add(stages);
        return page;
    }

    private Border BuildDpiCard(int stage, MouseDpiSettings settings)
    {
        var content = new Grid { RowSpacing = 18 };
        content.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        content.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var initialDpi = MouseDpiSettings.SnapToSupportedDpi(
            Math.Clamp(settings.GetStageDpi(stage), 100, 20000));

        var currentColor = settings.GetStageColor(stage);
        var selectedColor = Avalonia.Media.Color.FromRgb(
            currentColor.Red, currentColor.Green, currentColor.Blue);
        var header = new Grid { ColumnSpacing = 10 };
        AddStarColumns(header, 3);
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        header.Children.Add(Heading($"DPI {stage}", 15, accent: true));
        Grid.SetColumn(header.Children[^1], 0);

        var value = new TextBox
        {
            Text = initialDpi.ToString(),
            Width = 92,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        header.Children.Add(value);
        Grid.SetColumn(value, 1);

        var colorPreviewButton = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(3),
            Background = Brush("#303235"),
            BorderBrush = Brush("#484B4E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        var colorSwatch = new Border
        {
            Background = new SolidColorBrush(selectedColor),
            CornerRadius = new CornerRadius(3),
        };
        colorPreviewButton.Content = colorSwatch;
        header.Children.Add(colorPreviewButton);
        Grid.SetColumn(colorPreviewButton, 2);
        content.Children.Add(header);

        var slider = new Slider
        {
            Minimum = 100,
            Maximum = 20000,
            Value = initialDpi,
            TickFrequency = 50,
            Margin = new Thickness(0, 4, 0, 0),
        };
        Grid.SetRow(slider, 1);
        content.Children.Add(slider);

        var popup = new Popup
        {
            IsLightDismissEnabled = true,
            PlacementTarget = colorPreviewButton,
            MaxWidth = 340,
        };

        var popupBorder = new Border
        {
            Background = Brush("#202224"),
            BorderBrush = Brush("#484B4E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12),
        };
        var pickerLayout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("68,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnSpacing = 12,
            RowSpacing = 10,
        };
        var largePreview = new Border
        {
            Width = 68,
            Height = 68,
            CornerRadius = new CornerRadius(8),
            BorderBrush = Brush("#484B4E"),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(selectedColor),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetRowSpan(largePreview, 2);
        pickerLayout.Children.Add(largePreview);

        var controls = new StackPanel { Spacing = 5 };
        var hueSlider = new Slider { Minimum = 0, Maximum = 360, TickFrequency = 1 };
        var saturationSlider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1 };
        var valueSlider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1 };
        var saturationGradient = new Border { Height = 8, CornerRadius = new CornerRadius(4) };
        var valueGradient = new Border { Height = 8, CornerRadius = new CornerRadius(4) };
        var hueGradient = new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft,
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Avalonia.Media.Color.FromRgb(255, 0, 0) },
                    new GradientStop { Offset = 1 / 6.0, Color = Avalonia.Media.Color.FromRgb(255, 255, 0) },
                    new GradientStop { Offset = 2 / 6.0, Color = Avalonia.Media.Color.FromRgb(0, 255, 0) },
                    new GradientStop { Offset = 3 / 6.0, Color = Avalonia.Media.Color.FromRgb(0, 255, 255) },
                    new GradientStop { Offset = 4 / 6.0, Color = Avalonia.Media.Color.FromRgb(0, 0, 255) },
                    new GradientStop { Offset = 5 / 6.0, Color = Avalonia.Media.Color.FromRgb(255, 0, 255) },
                    new GradientStop { Offset = 1, Color = Avalonia.Media.Color.FromRgb(255, 0, 0) },
                },
            },
        };
        controls.Children.Add(ColorSliderRow("H", hueSlider, hueGradient));
        controls.Children.Add(ColorSliderRow("S", saturationSlider, saturationGradient));
        controls.Children.Add(ColorSliderRow("V", valueSlider, valueGradient));
        Grid.SetColumn(controls, 1);
        pickerLayout.Children.Add(controls);

        var hexRow = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        hexRow.Children.Add(Label("HEX", 11, Muted));
        var hexInput = new TextBox
        {
            Text = FormatColorHex(selectedColor),
            Width = 105,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        hexRow.Children.Add(hexInput);
        Grid.SetRow(hexRow, 1);
        Grid.SetColumn(hexRow, 1);
        pickerLayout.Children.Add(hexRow);

        var pickerStatus = Label("Escolha uma cor para este nível de DPI.", 11, Muted);
        Grid.SetRow(pickerStatus, 2);
        Grid.SetColumnSpan(pickerStatus, 2);
        pickerLayout.Children.Add(pickerStatus);

        var buttonRow = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var cancelButton = ActionButton("Cancelar");
        var applyColorButton = ActionButton("Aplicar", primary: true);
        buttonRow.Children.Add(cancelButton);
        buttonRow.Children.Add(applyColorButton);
        Grid.SetRow(buttonRow, 3);
        Grid.SetColumnSpan(buttonRow, 2);
        pickerLayout.Children.Add(buttonRow);
        popupBorder.Child = pickerLayout;
        popup.Child = popupBorder;
        popup.HorizontalAlignment = HorizontalAlignment.Left;
        popup.VerticalAlignment = VerticalAlignment.Top;
        popupBorder.PointerPressed += (_, args) => args.Handled = true;
        content.Children.Add(popup);

        var syncingPicker = false;
        var colorAtOpen = selectedColor;
        var (hue, saturation, brightness) = ColorToHsv(selectedColor);

        void SetPickerColor(Avalonia.Media.Color color, bool updateHsv)
        {
            selectedColor = color;
            largePreview.Background = new SolidColorBrush(color);
            colorSwatch.Background = new SolidColorBrush(color);
            hexInput.Text = FormatColorHex(color);
            if (updateHsv)
            {
                var hsv = ColorToHsv(color);
                hue = hsv.Hue;
                saturation = hsv.Saturation;
                brightness = hsv.Value;
                syncingPicker = true;
                hueSlider.Value = hue;
                saturationSlider.Value = saturation * 100;
                valueSlider.Value = brightness * 100;
                syncingPicker = false;
            }

            var pureHue = HsvToColor(hue, 1, 1);
            saturationGradient.Background = new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft,
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Avalonia.Media.Color.FromRgb(255, 255, 255) },
                    new GradientStop { Offset = 1, Color = pureHue },
                },
            };
            valueGradient.Background = new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft,
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Avalonia.Media.Color.FromRgb(0, 0, 0) },
                    new GradientStop { Offset = 1, Color = pureHue },
                },
            };
        }

        void SetPickerColorFromHsv()
        {
            if (syncingPicker)
            {
                return;
            }

            hue = hueSlider.Value;
            saturation = saturationSlider.Value / 100;
            brightness = valueSlider.Value / 100;
            SetPickerColor(HsvToColor(hue, saturation, brightness), updateHsv: false);
        }

        bool TryReadHex(out Avalonia.Media.Color color)
        {
            var text = hexInput.Text?.Trim().TrimStart('#');
            if (text?.Length == 6 &&
                byte.TryParse(text.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red) &&
                byte.TryParse(text.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green) &&
                byte.TryParse(text.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue))
            {
                color = Avalonia.Media.Color.FromRgb(red, green, blue);
                return true;
            }

            color = default;
            return false;
        }

        SetPickerColor(selectedColor, updateHsv: true);
        hueSlider.ValueChanged += (_, _) => SetPickerColorFromHsv();
        saturationSlider.ValueChanged += (_, _) => SetPickerColorFromHsv();
        valueSlider.ValueChanged += (_, _) => SetPickerColorFromHsv();
        hexInput.LostFocus += (_, _) =>
        {
            if (TryReadHex(out var color))
            {
                pickerStatus.Text = "Escolha uma cor para este nível de DPI.";
                pickerStatus.Foreground = Muted;
                SetPickerColor(color, updateHsv: true);
            }
            else
            {
                pickerStatus.Text = "HEX inválido. Use seis dígitos, por exemplo #FFAE00.";
                pickerStatus.Foreground = Brush("#FF7474");
            }
        };
        hexInput.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                if (TryReadHex(out var color))
                {
                    SetPickerColor(color, updateHsv: true);
                    pickerStatus.Text = "Escolha uma cor para este nível de DPI.";
                    pickerStatus.Foreground = Muted;
                }
                else
                {
                    pickerStatus.Text = "HEX inválido. Use seis dígitos, por exemplo #FFAE00.";
                    pickerStatus.Foreground = Brush("#FF7474");
                }

                args.Handled = true;
            }
        };

        colorPreviewButton.Click += (_, _) =>
        {
            var color = (_dpiSettings ?? settings).GetStageColor(stage);
            colorAtOpen = Avalonia.Media.Color.FromRgb(color.Red, color.Green, color.Blue);
            SetPickerColor(colorAtOpen, updateHsv: true);
            pickerStatus.Text = "Escolha uma cor para este nível de DPI.";
            pickerStatus.Foreground = Muted;
            popup.IsOpen = true;
        };
        colorPreviewButton.PointerPressed += (_, args) => args.Handled = true;
        cancelButton.Click += (_, _) =>
        {
            SetPickerColor(colorAtOpen, updateHsv: true);
            popup.IsOpen = false;
        };
        applyColorButton.Click += (_, _) =>
        {
            if (!TryReadHex(out var color))
            {
                pickerStatus.Text = "HEX inválido. Use seis dígitos, por exemplo #FFAE00.";
                pickerStatus.Foreground = Brush("#FF7474");
                return;
            }

            SetPickerColor(color, updateHsv: true);
            (_dpiSettings ?? settings).SetStageColor(stage, color.R, color.G, color.B);
            if (_dpiStatus is not null)
            {
                _dpiStatus.Text =
                    $"Cor do nível {stage} selecionada. Clique em Aplicar os 6 níveis para gravar no mouse.";
                _dpiStatus.Foreground = Accent;
            }

            popup.IsOpen = false;
        };

        slider.ValueChanged += (_, args) =>
        {
            if (!_updatingDpiControls)
            {
                UpdateDpiInput(stage, (int)Math.Round(args.NewValue), slider, value);
            }
        };
        value.LostFocus += (_, _) => CommitDpiInput(stage, slider, value);
        value.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                CommitDpiInput(stage, slider, value);
                args.Handled = true;
            }
        };

        var card = Card(content, padding: 18);
        card.BorderBrush = stage == settings.CurrentStage ? Accent : Brush("#383B3E");
        card.PointerPressed += (_, args) =>
        {
            for (var source = args.Source as Visual;
                 source is not null && source != card;
                 source = source.GetVisualParent())
            {
                if (source is Button or Slider or TextBox)
                {
                    return;
                }
            }

            _ = ApplySelectedDpiStageAsync(stage);
            args.Handled = true;
        };
        _dpiCards.Add(card);
        return card;
    }

    private Control ColorSliderRow(string label, Slider slider, Border gradient)
    {
        var value = Label(slider.Value.ToString("0"), 10, Muted);
        value.Width = 34;
        value.TextAlignment = Avalonia.Media.TextAlignment.Right;
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        heading.Children.Add(Label(label, 11, Muted));
        Grid.SetColumn(value, 1);
        heading.Children.Add(value);
        slider.ValueChanged += (_, args) => value.Text = args.NewValue.ToString("0");

        var row = new StackPanel { Spacing = 2 };
        row.Children.Add(heading);
        row.Children.Add(gradient);
        row.Children.Add(slider);
        return row;
    }

    private static string FormatColorHex(Avalonia.Media.Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static (double Hue, double Saturation, double Value) ColorToHsv(
        Avalonia.Media.Color color)
    {
        var red = color.R / 255.0;
        var green = color.G / 255.0;
        var blue = color.B / 255.0;
        var max = Math.Max(red, Math.Max(green, blue));
        var min = Math.Min(red, Math.Min(green, blue));
        var delta = max - min;

        var hue = delta == 0
            ? 0
            : max == red
                ? 60 * (((green - blue) / delta) % 6)
                : max == green
                    ? 60 * ((blue - red) / delta + 2)
                    : 60 * ((red - green) / delta + 4);
        if (hue < 0)
        {
            hue += 360;
        }

        return (hue, max == 0 ? 0 : delta / max, max);
    }

    private static Avalonia.Media.Color HsvToColor(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        var chroma = value * saturation;
        var secondary = chroma * (1 - Math.Abs((hue / 60 % 2) - 1));
        var offset = value - chroma;
        var (red, green, blue) = hue switch
        {
            < 60 => (chroma, secondary, 0d),
            < 120 => (secondary, chroma, 0d),
            < 180 => (0d, chroma, secondary),
            < 240 => (0d, secondary, chroma),
            < 300 => (secondary, 0d, chroma),
            _ => (chroma, 0d, secondary),
        };

        return Avalonia.Media.Color.FromRgb(
            (byte)Math.Round((red + offset) * 255),
            (byte)Math.Round((green + offset) * 255),
            (byte)Math.Round((blue + offset) * 255));
    }

    private void UpdateDpiInput(int stage, int dpi, Slider slider, TextBox value)
    {
        if (_dpiSettings is null)
        {
            return;
        }

        var snapped = MouseDpiSettings.SnapToSupportedDpi(Math.Clamp(dpi, 100, 20000));
        _updatingDpiControls = true;
        slider.Value = snapped;
        value.Text = snapped.ToString();
        _dpiSettings.SetStageDpi(stage, snapped);
        _updatingDpiControls = false;
    }

    private void CommitDpiInput(int stage, Slider slider, TextBox value)
    {
        if (int.TryParse(value.Text, out var dpi) && dpi is >= 100 and <= 20000)
        {
            UpdateDpiInput(stage, dpi, slider, value);
        }
        else if (_dpiSettings is not null)
        {
            value.Text = slider.Value.ToString("0");
        }
    }

    private async Task ApplySelectedDpiStageAsync(int stage)
    {
        if (_mouse is null || _dpiSettings is null || _applyDpiButton is null ||
            _dpiStatus is null || _applyDpiButton.IsEnabled == false)
        {
            return;
        }

        var pendingStages = GetDpiControlValues();
        var dpi = pendingStages[stage - 1];
        _dpiSettings.SelectStage(stage);
        SetSelectedDpiCard(stage);
        _dpiStatus.Text = $"Aplicando {dpi} DPI no nível {stage}...";
        _dpiStatus.Foreground = Accent;
        SetDpiBusy(true);
        try
        {
            var colors = _dpiSettings.GetStageColors();
            var fresh = await Task.Run(
                () => _mouse.ApplySelectedStage(stage, dpi, colors));
            for (var otherStage = 1; otherStage <= 6; otherStage++)
            {
                if (otherStage != stage)
                {
                    fresh.SetStageDpi(otherStage, pendingStages[otherStage - 1]);
                }
            }

            _dpiSettings = fresh;
            UpdateDpiInputs(fresh);
            _dpiStatus.Text = $"Nível {stage} aplicado e confirmado pelo mouse ({dpi} DPI).";
            _dpiStatus.Foreground = Brush("#65CC70");
        }
        catch (Exception exception)
        {
            _dpiStatus.Text = $"Falha ao aplicar DPI: {exception.Message}";
            _dpiStatus.Foreground = Brush("#FF7474");
        }
        finally
        {
            SetDpiBusy(false);
        }
    }

    private async Task ApplyAllDpiStagesAsync()
    {
        if (_mouse is null || _dpiSettings is null || _dpiStatus is null)
        {
            return;
        }

        var values = GetDpiControlValues();
        var activeStage = _dpiSettings.CurrentStage;
        _dpiStatus.Text = "Aplicando níveis de DPI...";
        _dpiStatus.Foreground = Accent;
        SetDpiBusy(true);
        try
        {
            var colors = _dpiSettings.GetStageColors();
            var fresh = await Task.Run(
                () => _mouse.ApplyDpiStages(values, activeStage, colors));
            _dpiSettings = fresh;
            UpdateDpiInputs(fresh);
            _dpiStatus.Text =
                "Os seis níveis de DPI foram gravados em seus respectivos níveis e confirmados pelo mouse.";
            _dpiStatus.Foreground = Brush("#65CC70");
        }
        catch (Exception exception)
        {
            _dpiStatus.Text = $"Falha ao aplicar DPI: {exception.Message}";
            _dpiStatus.Foreground = Brush("#FF7474");
        }
        finally
        {
            SetDpiBusy(false);
        }
    }

    private void UpdateDpiInputs(MouseDpiSettings settings)
    {
        _updatingDpiControls = true;
        for (var index = 0; index < _dpiCards.Count; index++)
        {
            var stage = index + 1;
            var value = MouseDpiSettings.SnapToSupportedDpi(
                Math.Clamp(settings.GetStageDpi(stage), 100, 20000));
            var content = (Grid)_dpiCards[index].Child!;
            var header = (Grid)content.Children[0];
            var input = (TextBox)header.Children[1];
            var colorButton = (Button)header.Children[2];
            var colorSwatch = (Border)colorButton.Content!;
            var slider = (Slider)content.Children[1];
            input.Text = value.ToString();
            slider.Value = value;
            var color = settings.GetStageColor(stage);
            colorSwatch.Background = new SolidColorBrush(
                Avalonia.Media.Color.FromRgb(color.Red, color.Green, color.Blue));
            settings.SetStageDpi(stage, value);
        }

        _updatingDpiControls = false;
        SetSelectedDpiCard(settings.CurrentStage);
    }

    private int[] GetDpiControlValues()
    {
        var values = new int[_dpiCards.Count];
        for (var index = 0; index < _dpiCards.Count; index++)
        {
            var content = (Grid)_dpiCards[index].Child!;
            var header = (Grid)content.Children[0];
            var input = (TextBox)header.Children[1];
            var slider = (Slider)content.Children[1];
            var entered = int.TryParse(input.Text, out var dpi) && dpi is >= 100 and <= 20000
                ? dpi
                : (int)Math.Round(slider.Value);
            values[index] = MouseDpiSettings.SnapToSupportedDpi(entered);
            _dpiSettings?.SetStageDpi(index + 1, values[index]);
        }

        return values;
    }

    private void SetSelectedDpiCard(int stage)
    {
        for (var index = 0; index < _dpiCards.Count; index++)
        {
            _dpiCards[index].BorderBrush =
                index + 1 == stage ? Accent : Brush("#383B3E");
        }
    }

    private void SetDpiBusy(bool isBusy)
    {
        if (_applyDpiButton is not null)
        {
            _applyDpiButton.IsEnabled = !isBusy;
        }

        foreach (var card in _dpiCards)
        {
            card.IsHitTestVisible = !isBusy;
        }
    }

    private Control BuildParametersPage()
    {
        var page = NewPage("Parâmetros",
            "Ajustes do sensor, resposta dos botões e economia de energia.");
        var columns = new Grid { ColumnSpacing = 18 };
        AddStarColumns(columns, 2);
        var left = new StackPanel { Spacing = 14 };
        left.Children.Add(SettingCard("╱  Endireitamento de linha",
            "Corrige o tremor ao mover o mouse em linha reta, ideal para desenho.",
            new ToggleSwitch { IsChecked = false, OnContent = "Ativado", OffContent = "Desativado" }));
        left.Children.Add(SettingCard("∿  Correção de ondulação",
            "Reduz jitter em movimentos rápidos do sensor.",
            new ToggleSwitch { IsChecked = false, OnContent = "Ativado", OffContent = "Desativado" }));
        left.Children.Add(ChoiceCard("▣  Atraso de debounce de chave",
            "Evita cliques repetidos causados pelo contato do botão.",
            ["4ms", "6ms", "8ms", "10ms", "12ms", "14ms", "16ms", "18ms", "20ms"],
            "8ms"));

        var right = new StackPanel { Spacing = 14 };
        right.Children.Add(ChoiceCard("◷  Tempo de sono nível 1",
            "Suspende a iluminação após um período sem atividade.",
            ["0.5min", "1min", "2min", "3min", "5min", "10min", "15min", "20min"],
            "0.5min"));
        right.Children.Add(ChoiceCard("◷  Tempo de sono nível 2",
            "Suspensão profunda para economizar ainda mais energia.",
            ["1min", "2min", "3min", "5min", "8min", "10min", "15min", "20min"],
            "10min"));
        Grid.SetColumn(right, 1);
        columns.Children.Add(left);
        columns.Children.Add(right);
        page.Children.Add(columns);
        return page;
    }

    private Control BuildMappingPage()
    {
        var page = NewPage("Remapeamento de tecla",
            "Selecione um botão, escolha a função desejada e aplique ao mouse.");

        var mappings = new Dictionary<int, byte>();
        var slotButtons = new Dictionary<int, Button>();
        var slotFunctionLabels = new Dictionary<int, TextBlock>();
        var slotPanel = new StackPanel { Spacing = 12 };
        slotPanel.Children.Add(Heading("Botões do mouse", 15, accent: true));

        var slots = new WrapPanel { Orientation = Orientation.Horizontal };
        int? selectedSlot = null;
        var mappingsLoaded = false;
        var isApplying = false;
        var functionSelector = new ComboBox
        {
            ItemsSource = ButtonFunctions.Select(function => function.Name).ToArray(),
            MinHeight = 40,
        };
        var applyButton = ActionButton("Aplicar", primary: true);
        applyButton.IsEnabled = false;
        var device = _mouse;
        var mappingStatus = Label(
            device is null ? "Conecte um mouse para carregar os mapeamentos." : "Lendo os mapeamentos do mouse...",
            12, device is null ? Brush("#FF7474") : Muted);
        _mappingStatus = mappingStatus;

        void UpdateApplyAvailability()
        {
            var hasSelectedSlot = selectedSlot.HasValue;
            functionSelector.IsEnabled = mappingsLoaded && hasSelectedSlot && !isApplying;
            applyButton.IsEnabled =
                mappingsLoaded && hasSelectedSlot && !isApplying &&
                functionSelector.SelectedItem is string;
        }

        void SelectSlot(int slot)
        {
            selectedSlot = slot;
            foreach (var (number, button) in slotButtons)
            {
                if (number == slot)
                {
                    button.Classes.Add("selected");
                }
                else
                {
                    button.Classes.Remove("selected");
                }
            }

            functionSelector.SelectedItem = mappings.TryGetValue(slot, out var action)
                ? ButtonFunctions.FirstOrDefault(function => function.Action == action)?.Name
                : null;

            var physicalButton = PhysicalButtons.First(button => button.Slot == slot);
            if (mappings.TryGetValue(slot, out action))
            {
                var function = ButtonFunctions.FirstOrDefault(item => item.Action == action);
                mappingStatus.Text = function is null
                    ? $"Ação atual de '{physicalButton.Name}': não reconhecida (0x{action:X2})."
                    : $"'{physicalButton.Name}' selecionado · função atual: {function.Name}.";
                mappingStatus.Foreground = Muted;
            }
            else
            {
                mappingStatus.Text = $"'{physicalButton.Name}' selecionado.";
                mappingStatus.Foreground = Muted;
            }

            UpdateApplyAvailability();
        }

        foreach (var physicalButton in PhysicalButtons)
        {
            var functionLabel = Label("Lendo...", 10, Muted);
            var content = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    Heading(physicalButton.Name, 12),
                    functionLabel,
                },
            };
            var button = new Button
            {
                Content = content,
                Width = 96,
                Height = 62,
                Margin = new Thickness(3),
                Padding = new Thickness(5),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            button.Classes.Add("ChoiceButton");
            button.Click += (_, _) => SelectSlot(physicalButton.Slot);
            slots.Children.Add(button);
            slotButtons.Add(physicalButton.Slot, button);
            slotFunctionLabels.Add(physicalButton.Slot, functionLabel);
        }

        slotPanel.Children.Add(slots);

        var mouse = MouseIllustration();
        mouse.Width = 160;
        mouse.Height = 300;
        mouse.VerticalAlignment = VerticalAlignment.Center;
        mouse.HorizontalAlignment = HorizontalAlignment.Center;

        var functionPanel = new StackPanel { Spacing = 12 };
        functionPanel.Children.Add(Heading("RATO", 15, accent: true));
        functionPanel.Children.Add(Label("Função do botão selecionado", 12, Muted));
        functionPanel.Children.Add(functionSelector);
        applyButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        applyButton.Click += async (_, _) =>
        {
            if (device is null || selectedSlot is not int slot ||
                functionSelector.SelectedItem is not string functionName)
            {
                return;
            }

            var function = ButtonFunctions.FirstOrDefault(item => item.Name == functionName);
            if (function is null)
            {
                mappingStatus.Text = "Selecione uma função válida antes de aplicar.";
                mappingStatus.Foreground = Brush("#FF7474");
                return;
            }

            isApplying = true;
            UpdateApplyAvailability();
            var buttonName = PhysicalButtons.First(button => button.Slot == slot).Name;
            mappingStatus.Text = $"Aplicando '{function.Name}' a '{buttonName}'...";
            mappingStatus.Foreground = Accent;
            try
            {
                await Task.Run(() =>
                    device.WriteButtonMapping(slot, function.Action, allowReadOnly: slot == 5));
                mappings[slot] = function.Action;
                slotFunctionLabels[slot].Text = function.Name;
                mappingStatus.Text = $"Função '{function.Name}' aplicada a '{buttonName}'.";
                mappingStatus.Foreground = Brush("#65CC70");
            }
            catch (Exception exception)
            {
                mappingStatus.Text = $"Não foi possível aplicar a função: {exception.Message}";
                mappingStatus.Foreground = Brush("#FF7474");
            }
            finally
            {
                isApplying = false;
                UpdateApplyAvailability();
            }
        };
        functionPanel.Children.Add(applyButton);

        var layout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("180,*,270"),
            ColumnSpacing = 18,
            MinHeight = 350,
        };
        Grid.SetColumn(mouse, 0);
        Grid.SetColumn(slotPanel, 1);
        Grid.SetColumn(functionPanel, 2);
        layout.Children.Add(mouse);
        layout.Children.Add(slotPanel);
        layout.Children.Add(functionPanel);
        page.Children.Add(Card(layout, padding: 20));

        page.Children.Add(mappingStatus);

        var reset = ActionButton("Redefinir para o padrão");
        reset.HorizontalAlignment = HorizontalAlignment.Center;
        reset.Width = 270;
        reset.Click += async (_, _) =>
        {
            await ResetMappingAsync();
            if (device is not null)
            {
                await LoadMappingsAsync();
            }
        };
        page.Children.Add(reset);

        functionSelector.SelectionChanged += (_, _) => UpdateApplyAvailability();
        SelectSlot(1);
        _ = LoadMappingsAsync();
        return page;

        async Task LoadMappingsAsync()
        {
            if (device is null)
            {
                return;
            }

            mappingsLoaded = false;
            UpdateApplyAvailability();
            mappingStatus.Text = "Lendo os mapeamentos do mouse...";
            mappingStatus.Foreground = Accent;
            try
            {
                var report = await Task.Run(device.ReadButtonMapping);
                if (report.Length < 59)
                {
                    throw new InvalidDataException("O relatório de botões recebido está incompleto.");
                }

                mappings.Clear();
                foreach (var physicalButton in PhysicalButtons)
                {
                    var action = report[3 + 3 * (physicalButton.Slot - 1)];
                    mappings.Add(physicalButton.Slot, action);
                    var function = ButtonFunctions.FirstOrDefault(item => item.Action == action);
                    slotFunctionLabels[physicalButton.Slot].Text =
                        function?.Name ?? $"0x{action:X2}";
                }

                mappingsLoaded = true;
                SelectSlot(selectedSlot ?? 1);
                mappingStatus.Text = "Mapeamentos dos sete botões carregados do mouse.";
                mappingStatus.Foreground = Muted;
            }
            catch (Exception exception)
            {
                mappingStatus.Text = $"Não foi possível ler os mapeamentos: {exception.Message}";
                mappingStatus.Foreground = Brush("#FF7474");
            }
        }
    }

    private async Task ResetMappingAsync()
    {
        if (_mouse is null || _mappingStatus is null)
        {
            return;
        }

        _mappingStatus.Text = "Redefinindo mapeamento para o padrão...";
        _mappingStatus.Foreground = Accent;
        try
        {
            await Task.Run(() =>
            {
                var defaults = new[] { (5, MacMouseDevice.DpiPlusAction),
                    (1, MacMouseDevice.LeftClickAction), (2, MacMouseDevice.RightClickAction),
                    (3, MacMouseDevice.MiddleClickAction), (4, MacMouseDevice.DisabledAction),
                    (6, MacMouseDevice.DpiMinusAction), (7, MacMouseDevice.ForwardAction),
                    (8, MacMouseDevice.BackAction) };
                foreach (var (slot, action) in defaults)
                {
                    _mouse.WriteButtonMapping(slot, action, allowReadOnly: slot == 5);
                }
            });
            _mappingStatus.Text = "Mapeamento redefinido para o padrão.";
            _mappingStatus.Foreground = Brush("#65CC70");
        }
        catch (Exception exception)
        {
            _mappingStatus.Text = $"Não foi possível redefinir: {exception.Message}";
            _mappingStatus.Foreground = Brush("#FF7474");
        }
    }

    private async Task SetPollingRateAsync(string rateLabel, byte rateByte, Button clickedButton)
    {
        if (_mouse is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => _mouse.WritePollingRate(rateByte));
            _currentPollingRate = rateLabel;

            // Update visual selection
            if (_selectedRateButton is not null)
            {
                _selectedRateButton.Classes.Remove("selected");
            }
            clickedButton.Classes.Add("selected");
            _selectedRateButton = clickedButton;

            // Show status briefly
            var oldText = _mappingStatus?.Text;
            _mappingStatus.Text = $"Taxa de polling definida para {rateLabel}.";
            _mappingStatus.Foreground = Brush("#65CC70");
            _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _mappingStatus.Text = oldText;
                    _mappingStatus.Foreground = Muted;
                });
            });
        }
        catch (Exception exception)
        {
            _mappingStatus.Text = $"Não foi possível definir polling rate: {exception.Message}";
            _mappingStatus.Foreground = Brush("#FF7474");
        }
    }

    private Button? _selectedRateButton;
    private string _currentPollingRate = "500Hz";

    private Control BuildPerformancePage()
    {
        var page = NewPage("Desempenho",
            "Escolha a taxa de polling e visualize o dispositivo.");
        var preview = new Grid
        {
            MinHeight = 390,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var mouse = MouseIllustration();
        mouse.HorizontalAlignment = HorizontalAlignment.Center;
        mouse.VerticalAlignment = VerticalAlignment.Center;
        mouse.Height = 300;
        preview.Children.Add(mouse);
        page.Children.Add(Card(preview, padding: 22));

        var rates = new[] { ("125Hz", MacMouseDevice.PollingRate125Hz), ("250Hz", MacMouseDevice.PollingRate250Hz), ("500Hz", MacMouseDevice.PollingRate500Hz), ("1000Hz", MacMouseDevice.PollingRate1000Hz) };
        var rateGrid = new Grid { ColumnSpacing = 8 };
        AddStarColumns(rateGrid, rates.Length);
        Button? selectedButton = null;
        for (var index = 0; index < rates.Length; index++)
        {
            var (rateLabel, rateByte) = rates[index];
            var isSelected = rateLabel == _currentPollingRate;
            var button = ChoiceButton(rateLabel, isSelected);
            button.Click += async (_, _) => await SetPollingRateAsync(rateLabel, rateByte, button);
            if (isSelected)
            {
                selectedButton = button;
            }
            Grid.SetColumn(button, index);
            rateGrid.Children.Add(button);
        }
        _selectedRateButton = selectedButton;

        var rateContent = new StackPanel { Spacing = 15 };
        rateContent.Children.Add(Heading("◉  Taxa de polling", 16, accent: true));
        rateContent.Children.Add(rateGrid);
        var captions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        captions.Children.Add(Label("Escritório · Diário", 11, Muted));
        var games = Label("Jogos", 11, Accent);
        games.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(games, 1);
        captions.Children.Add(games);
        rateContent.Children.Add(captions);
        page.Children.Add(Card(rateContent, padding: 20));
        return page;
    }

    private Control BuildProfilesPage()
    {
        var page = NewPage("Configuração",
            "Alterne entre perfis salvos no mouse ou gerencie configurações locais.");
        var columns = new Grid { ColumnSpacing = 20 };
        AddStarColumns(columns, 2);

        var local = new StackPanel { Spacing = 11 };
        local.Children.Add(Heading("Configuração local", 19, accent: true));
        local.Children.Add(Heading("Configuração integrada", 14));
        local.Children.Add(Label("Alterne entre os perfis salvos no mouse (Profile 1–5).",
            12, Muted));
        for (var profile = 1; profile <= 5; profile++)
        {
            var card = Card(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children =
                {
                    Label(profile == 1 ? "●" : "○", 14, Accent),
                    Label($"Perfil {profile}", 14, TextForeground),
                },
            }, padding: 13);
            local.Children.Add(card);
        }

        local.Children.Add(Heading("Configuração personalizada", 15, accent: true));
        local.Children.Add(Card(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                Label("●", 13, Accent),
                Label("Configuração personalizada 1", 13, TextForeground),
                Label("↓   ↑   ▢", 13, Accent),
            },
        }, padding: 13));

        var cloud = new StackPanel { Spacing = 12 };
        var cloudHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        cloudHeader.Children.Add(Heading("Configuração de nuvem", 19, accent: true));
        var cloudCount = Label("(1/20)   ⟳", 13, Muted);
        Grid.SetColumn(cloudCount, 1);
        cloudHeader.Children.Add(cloudCount);
        cloud.Children.Add(cloudHeader);
        cloud.Children.Add(Label("Configurações armazenadas na nuvem.", 12, Muted));
        cloud.Children.Add(Card(new StackPanel
        {
            Spacing = 7,
            Children =
            {
                Heading("103_Configuração_02_12_2026", 14, accent: true),
                Label("02/12/2026, 04:12 · v1", 11, Muted),
            },
        }, padding: 16));
        cloud.Children.Add(ActionButton("＋  Nova configuração"));
        Grid.SetColumn(cloud, 1);
        columns.Children.Add(local);
        columns.Children.Add(cloud);
        page.Children.Add(columns);
        return page;
    }

    private Control BuildPlaceholderPage(string title)
    {
        var page = NewPage(title, "Esta tela está preparada para receber a lógica futuramente.");
        page.Children.Add(Card(Label("Interface de demonstração — sem comunicação com o mouse.",
            15, Muted), padding: 24));
        return page;
    }

    private Control SettingCard(string title, string description, Control setting)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(Heading(title, 15, accent: true));
        Grid.SetColumn(setting, 1);
        setting.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(setting);

        var content = new StackPanel { Spacing = 9 };
        content.Children.Add(header);
        content.Children.Add(Label(description, 12, Muted));
        return Card(content, padding: 18);
    }

    private Control ChoiceCard(string title, string description, string[] options,
        string selected)
    {
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Heading(title, 15, accent: true));
        content.Children.Add(Label(description, 12, Muted));
        content.Children.Add(ChoiceWrap(options, selected));
        return Card(content, padding: 18);
    }

    private Control ChoiceWrap(string[] options, string selected)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var option in options)
        {
            var button = ChoiceButton(option, option == selected);
            button.Margin = new Thickness(3);
            wrap.Children.Add(button);
        }

        return wrap;
    }

    private Control MouseIllustration()
    {
        return new Image
        {
            Source = MouseImage,
            Width = 185,
            Height = 355,
            Stretch = Avalonia.Media.Stretch.Uniform,
        };
    }

    private static Bitmap MouseImage
    {
        get
        {
            if (_mouseBitmap is not null)
            {
                return _mouseBitmap;
            }

            using var stream = AssetLoader.Open(new Uri("avares://AvalonMouse/src/resources/mouse_new.png"));
            _mouseBitmap = new Bitmap(stream);
            return _mouseBitmap;
        }
    }

    private StackPanel NewPage(string title, string subtitle)
    {
        var page = new StackPanel
        {
            Margin = new Thickness(30, 25, 30, 30),
            Spacing = 18,
        };
        page.Children.Add(Heading(title, 23, accent: true));
        page.Children.Add(Label(subtitle, 13, Muted));
        return page;
    }

    private Control ActionRow(params Button[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 9,
        };
        foreach (var button in buttons)
        {
            row.Children.Add(button);
        }

        return row;
    }

    private Button ActionButton(string text, bool primary = false)
    {
        var button = new Button { Content = text };
        button.Classes.Add(primary ? "PrimaryButton" : "ActionButton");
        return button;
    }

    private Button ChoiceButton(string text, bool selected)
    {
        var button = new Button { Content = text };
        button.Classes.Add("ChoiceButton");
        if (selected)
        {
            button.Classes.Add("selected");
        }

        return button;
    }

    private static Border Card(Control content, double padding = 16) =>
        new()
        {
            Background = CardBackground,
            BorderBrush = Brush("#383B3E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(padding),
            Child = content,
        };

    private static TextBlock Heading(string text, double size, bool accent = false) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontWeight = FontWeight.SemiBold,
            Foreground = accent ? Accent : TextForeground,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

    private static TextBlock Label(string text, double size, IBrush color) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = color,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

    private static void AddStarColumns(Grid grid, int count)
    {
        for (var index = 0; index < count; index++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }
    }

    private static void AddAutoRows(Grid grid, int count)
    {
        for (var index = 0; index < count; index++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
    }
}
