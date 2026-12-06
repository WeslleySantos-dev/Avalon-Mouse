using System.Runtime.InteropServices;
using System.Text;

namespace AvalonMouse;

internal sealed class MacMouseDevice : IDisposable
{
    private const int VendorId = 0x1D57;
    private const int DongleProductId = 0xFA60;
    private const int WiredProductId = 0xFA61;
    private const int FeatureReportType = 2;
    private const int InputReportType = 0;
    private const uint BatteryReportId = 0x03;
    private const byte ButtonsReportId = 0x08;
    private const byte BatteryMessage = 0x40;
    private const byte BatteryMessageAlternate = 0x41;
    private const byte DpiCycleMessage = 0x10;
    internal const byte DpiPlusAction = 0x0E;
    internal const byte DpiMinusAction = 0x0F;
    internal const byte DisabledAction = 0x01;
    internal const byte LeftClickAction = 0x02;
    internal const byte RightClickAction = 0x03;
    internal const byte MiddleClickAction = 0x04;
    internal const byte BackAction = 0x05;
    internal const byte ForwardAction = 0x06;
    internal const byte DoubleClickAction = 0x07;
    internal const byte ScrollUpAction = 0x09;
    internal const byte ScrollDownAction = 0x0A;
    internal const byte DpiCycleAction = 0x0D;
    internal const byte EasyAimAction = 0x10;
    internal const byte PollingRateReportId = 0x06;
    internal const byte PollingRate125Hz = 0x08;
    internal const byte PollingRate250Hz = 0x04;
    internal const byte PollingRate500Hz = 0x02;
    internal const byte PollingRate1000Hz = 0x01;
    private const uint Success = 0;
    private const uint ExclusiveAccess = 0xE00002C5;
    private const uint ReportRejected = 0xE0005000;
    private const uint Timeout = 0xE00002D6;
    private const double ReportTimeoutSeconds = 1.2;

    private readonly Dictionary<byte, int> _featureLengths;
    private readonly object _pendingReadsLock = new();
    private readonly List<PendingReportRead> _pendingReads = [];
    private int _batteryPercent = -1;
    private readonly ManualResetEventSlim _runLoopReady = new();
    private GCHandle _inputReportBufferPin;
    private byte[]? _inputReportBuffer;
    private Native.IoHidReportCallback? _inputReportCallback;
    private Thread? _runLoopThread;
    private IntPtr _runLoop;
    private Exception? _runLoopError;
    private bool _isOpen;
    private bool _isDisposed;

    private MacMouseDevice(IntPtr device, string name, int productId, int locationId,
        Dictionary<byte, int> featureLengths)
    {
        Handle = device;
        Name = name;
        ProductId = productId;
        LocationId = locationId;
        _featureLengths = featureLengths;
    }

    public IntPtr Handle { get; }
    public string Name { get; }
    public int ProductId { get; }
    public int LocationId { get; }
    public bool IsWireless => ProductId == DongleProductId;
    public string Connection => ProductId == DongleProductId ? "2.4G" : "USB-C";
    public int? BatteryPercent
    {
        get
        {
            var percent = Volatile.Read(ref _batteryPercent);
            return percent is >= 0 and <= 100 ? percent : null;
        }
    }

    public event Action<int>? BatteryLevelChanged;
    public event Action<int>? DpiStageChanged;
    public event Action<byte>? PhysicalButtonPressed;

    public static IReadOnlyList<MacMouseDevice> Enumerate()
    {
        EnsureMacOS();
        var matching = Native.IOServiceMatching("IOHIDDevice");
        if (matching == IntPtr.Zero)
        {
            throw new InvalidOperationException("IOKit não encontrou a classe IOHIDDevice.");
        }

        var vendor = VendorId;
        var vendorKey = CreateString("VendorID");
        var vendorNumber = Native.CFNumberCreate(IntPtr.Zero, 3, ref vendor);
        if (vendorNumber == IntPtr.Zero)
        {
            Native.CFRelease(vendorKey);
            throw new InvalidOperationException("Não foi possível criar o filtro do fabricante HID.");
        }

        try
        {
            Native.CFDictionarySetValue(matching, vendorKey, vendorNumber);
        }
        finally
        {
            Native.CFRelease(vendorKey);
            Native.CFRelease(vendorNumber);
        }

        var result = Native.IOServiceGetMatchingServices(0, matching, out var iterator);
        if (result != 0)
        {
            throw IokitError("IOServiceGetMatchingServices", unchecked((uint)result));
        }

        var devices = new List<MacMouseDevice>();
        try
        {
            while (true)
            {
                var service = Native.IOIteratorNext(iterator);
                if (service == 0)
                {
                    break;
                }

                var device = Native.IOHIDDeviceCreate(IntPtr.Zero, service);
                Native.IOObjectRelease(service);
                if (device == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    var productId = ReadNumberProperty(device, "ProductID");
                    if (productId is not (DongleProductId or WiredProductId))
                    {
                        Native.CFRelease(device);
                        continue;
                    }

                    // Try to read ReportDescriptor - may not be available until device is opened
                    // or may differ between dongle and wired modes
                    var descriptor = ReadDataProperty(device, "ReportDescriptor");
                    var featureLengths = ParseFeatureReportLengths(descriptor);
                    
                    // If descriptor is not available or doesn't have the expected reports,
                    // don't filter out the device - it may still work in wired mode
                    if (descriptor != null && descriptor.Length > 0 &&
                        !featureLengths.ContainsKey(0x04) && !featureLengths.ContainsKey(0xA0))
                    {
                        Native.CFRelease(device);
                        continue;
                    }
                    // else: descriptor unavailable or has required reports - allow device

                    devices.Add(new MacMouseDevice(
                        device,
                        ReadStringProperty(device, "Product") ?? "Attack Shark",
                        productId,
                        ReadNumberProperty(device, "LocationID"),
                        featureLengths));
                }
                catch
                {
                    Native.CFRelease(device);
                    throw;
                }
            }
        }
        catch
        {
            foreach (var device in devices)
            {
                device.Dispose();
            }

            throw;
        }
        finally
        {
            Native.IOObjectRelease(iterator);
        }

        return devices
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(device => device.LocationId)
            .ToArray();
    }

    public void Open()
    {
        ThrowIfDisposed();
        EnsureHandle();
        if (_isOpen)
        {
            return;
        }

        var result = unchecked((uint)Native.IOHIDDeviceOpen(Handle, 0));
        if (result == ExclusiveAccess)
        {
            result = unchecked((uint)Native.IOHIDDeviceOpen(Handle, 1));
            _isOpen = result == Success;
        }
        else
        {
            _isOpen = result == Success;
        }

        if (!_isOpen)
        {
            throw IokitError("IOHIDDeviceOpen", result);
        }

        // Tenta iniciar o loop de leitura HID para receber input reports
        // (botões físicos, bateria). Se falhar (sem permissão de Input Monitoring),
        // continua sem ele: a configuração via feature reports ainda funciona.
        try
        {
            StartReportRunLoop();
        }
        catch
        {
            // Loop de leitura não disponível; apenas feature reports síncronos funcionarão.
        }
    }

    public MouseDpiSettings ReadDpi()
    {
        Open();
        var length = GetTransferLength(0x04);
        var grantLength = GetTransferLength(0xA0);
        if (length != 52 || grantLength != 8)
        {
            throw new InvalidDataException(
                $"Tamanhos HID incompatíveis: DPI={length}, permissão={grantLength}.");
        }

        Exception? lastError = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Thread.Sleep(100);
                var timeout = 1.0 + 0.5 * attempt;
                var grant = new byte[grantLength];
                grant[0] = 0xA0;
                grant[1] = 0x04;
                grant[2] = checked((byte)length);
                grant[4] = 0x01;
                SetFeature(grant);
                Thread.Sleep(250);

                try
                {
                    _ = GetFeature(0xA0, grantLength, timeout);
                }
                catch (IOException)
                {
                    // The cached grant response is advisory; the report read is authoritative.
                }

                for (var readAttempt = 0; readAttempt < 2; readAttempt++)
                {
                    try
                    {
                        return MouseDpiSettings.Parse(GetFeature(0x04, length, timeout));
                    }
                    catch (IOException exception)
                    {
                        lastError = exception;
                        if (readAttempt == 0)
                        {
                            Thread.Sleep(250);
                        }
                    }
                }
            }
            catch (IOException exception)
            {
                lastError = exception;
            }

            if (attempt < 3)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }

        throw new IOException(
            $"Não foi possível ler uma resposta DPI válida do mouse. {lastError?.Message}");
    }

    public MouseDpiSettings ApplySelectedStage(
        int stage,
        int dpi,
        IReadOnlyList<(byte Red, byte Green, byte Blue)> stageColors)
    {
        var settings = ReadDpi();
        settings.SetStageDpi(stage, dpi);
        SetStageColors(settings, stageColors);
        return WriteAndVerify(settings, stage);
    }

    public MouseDpiSettings ApplyDpiStages(
        IEnumerable<int> stageValues,
        int activeStage,
        IReadOnlyList<(byte Red, byte Green, byte Blue)> stageColors)
    {
        var settings = ReadDpi();
        var values = stageValues.ToArray();
        if (values.Length != 6)
        {
            throw new ArgumentException("São necessários seis níveis de DPI.", nameof(stageValues));
        }

        for (var stage = 1; stage <= values.Length; stage++)
        {
            settings.SetStageDpi(stage, values[stage - 1]);
        }

        SetStageColors(settings, stageColors);
        return WriteAndVerify(settings, activeStage);
    }

    private static void SetStageColors(
        MouseDpiSettings settings,
        IReadOnlyList<(byte Red, byte Green, byte Blue)> stageColors)
    {
        ArgumentNullException.ThrowIfNull(stageColors);
        if (stageColors.Count != 6)
        {
            throw new ArgumentException("São necessárias seis cores de DPI.", nameof(stageColors));
        }

        for (var stage = 1; stage <= stageColors.Count; stage++)
        {
            var (red, green, blue) = stageColors[stage - 1];
            settings.SetStageColor(stage, red, green, blue);
        }
    }

    public void ConfigureDpiPlusButton()
    {
        Open();
        const byte profile = 1;
        const int slotOffset = 3 + 3 * (5 - 1);
        var original = ReadButtonReport(profile);
        var currentAction = original[slotOffset];
        if (currentAction == DpiPlusAction)
        {
            return;
        }

        if (currentAction is not (0x00 or 0x01))
        {
            throw new IOException(
                $"O slot DPI+ já possui outra ação (0x{currentAction:X2}); ela foi preservada.");
        }

        var report = (byte[])original.Clone();
        report[1] = checked((byte)report.Length);
        report[slotOffset] = DpiPlusAction;
        report[slotOffset + 1] = 0;
        report[slotOffset + 2] = 0;
        report[57] = 0;
        report[58] = (byte)(report.Skip(3).Take(54).Sum(value => (int)value) & 0xFF);
        SetFeature(report);
        Thread.Sleep(250);

        Exception? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            byte[]? fresh = null;
            try
            {
                fresh = ReadButtonReport(profile);
            }
            catch (IOException exception)
            {
                lastError = exception;
            }

            if (fresh is not null)
            {
                if (fresh[slotOffset] == DpiPlusAction &&
                    OtherButtonSlotsMatch(original, fresh))
                {
                    return;
                }
            }

            lastError = new IOException(
                fresh[slotOffset] != DpiPlusAction
                    ? "O mouse não manteve a ação DPI+ no slot 5."
                    : "A leitura mostrou alterações em outros botões; elas não foram aceitas.");

            if (attempt < 2)
            {
                Thread.Sleep(250);
            }
        }

        throw new IOException(
            "O mouse não confirmou a configuração de DPI+. O firmware pode bloquear o slot 5. ",
            lastError);
    }

    public byte[] ReadButtonMapping()
    {
        return ReadButtonReport(1);
    }

    public byte WaitForPhysicalButton(TimeSpan timeout)
    {
        Open();
        byte? pressedButton = null;
        var waitHandle = new ManualResetEventSlim(false);
        Action<byte> handler = buttonId =>
        {
            pressedButton = buttonId;
            waitHandle.Set();
        };

        PhysicalButtonPressed += handler;

        try
        {
            var signaled = waitHandle.Wait(timeout);
            return signaled && pressedButton.HasValue ? pressedButton.Value : (byte)0;
        }
        finally
        {
            PhysicalButtonPressed -= handler;
        }
    }

    public Task WriteButtonMappingAsync(int slot, byte action, byte modifier = 0, byte key = 0,
        bool allowReadOnly = false)
    {
        WriteButtonMapping(slot, action, modifier, key, allowReadOnly);
        return Task.CompletedTask;
    }

    public void WriteButtonMapping(int slot, byte action, byte modifier = 0, byte key = 0,
        bool allowReadOnly = false)
    {
        Open();
        const byte profile = 1;
        const int slotCount = 18;
        if (slot < 1 || slot > slotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot), "Slot deve estar entre 1 e 18.");
        }
        if (slot == 5 && !allowReadOnly)
        {
            throw new InvalidOperationException("O slot 5 é read-only e não pode ser alterado.");
        }

        var original = ReadButtonReport(profile);
        var slotOffset = 3 + 3 * (slot - 1);

        var report = (byte[])original.Clone();
        report[slotOffset] = action;
        report[slotOffset + 1] = modifier;
        report[slotOffset + 2] = key;
        report[57] = 0;
        report[58] = (byte)(report.Skip(3).Take(54).Sum(value => (int)value) & 0xFF);
        SetFeature(report);
        Thread.Sleep(250);

        Exception? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            byte[]? fresh = null;
            try
            {
                fresh = ReadButtonReport(profile);
            }
            catch (IOException exception)
            {
                lastError = exception;
            }

            if (fresh is not null &&
                fresh[slotOffset] == action &&
                fresh[slotOffset + 1] == modifier &&
                fresh[slotOffset + 2] == key)
            {
                return;
            }

            lastError = new IOException($"O mouse não confirmou a configuração do botão no slot {slot}.");

            if (attempt < 2)
            {
                Thread.Sleep(250);
            }
        }

        throw new IOException($"Não foi possível configurar o botão no slot {slot}.", lastError);
    }

    public byte ReadPollingRate()
    {
        Open();
        var length = GetTransferLength(PollingRateReportId);
        if (length < 4)
        {
            throw new InvalidDataException($"Tamanho de relatório de polling inválido: {length}");
        }

        Exception? lastError = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Thread.Sleep(100);
                var timeout = 1.0 + 0.5 * attempt;
                var grant = new byte[8]; // grant length
                grant[0] = PollingRateReportId;
                grant[1] = 0x03; // request rate
                grant[2] = checked((byte)length);
                grant[4] = 0x01;
                SetFeature(grant);
                Thread.Sleep(250);

                var report = GetFeature(PollingRateReportId, length, timeout);
                if (report.Length >= 4 && report[3] != 0)
                {
                    return report[3];
                }
            }
            catch (IOException exception)
            {
                lastError = exception;
            }
            if (attempt < 3)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }

        throw new IOException("Não foi possível ler a taxa de polling do mouse.", lastError);
    }

    public void WritePollingRate(byte rateId)
    {
        Open();
        var length = GetTransferLength(PollingRateReportId);
        if (length < 4)
        {
            throw new InvalidDataException($"Tamanho de relatório de polling inválido: {length}");
        }

        // Build the polling rate report: [reportId, length, ..., rateByte]
        var report = new byte[length];
        report[0] = PollingRateReportId;
        report[1] = checked((byte)length);
        // byte[2] can be 0 or other config
        report[3] = rateId;

        Exception? lastError = null;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var result = unchecked((uint)Native.IOHIDDeviceSetReport(
                Handle, FeatureReportType, PollingRateReportId, report, report.Length));
            if (result == Success)
            {
                return;
            }

            lastError = IokitError($"IOHIDDeviceSetReport(0x{PollingRateReportId:X2})", result);
            if (result is not (ReportRejected or Timeout))
            {
                break;
            }

            if (attempt < 11)
            {
                Thread.Sleep(Math.Min(50 * (1 << Math.Min(attempt, 4)), 500));
            }
        }

        throw lastError ?? new IOException("A gravação de polling rate falhou sem retornar um erro.");
    }

    public void Close()
    {
        StopReportRunLoop();
        if (_isOpen)
        {
            _ = Native.IOHIDDeviceClose(Handle, 0);
            _isOpen = false;
        }
    }

    private MouseDpiSettings WriteAndVerify(MouseDpiSettings settings, int activeStage)
    {
        var report = settings.BuildReport(settings.GetStageValues(), activeStage);
        SetFeature(report);
        Thread.Sleep(250);

        var fresh = ReadDpi();
        if (fresh.CurrentStage != activeStage ||
            Enumerable.Range(1, 6).Any(stage =>
                fresh.GetStageDpi(stage) != settings.GetStageDpi(stage) ||
                fresh.GetStageColor(stage) != settings.GetStageColor(stage)))
        {
            throw new IOException(
                $"O mouse não confirmou DPI {settings.GetStageDpi(activeStage)} no nível {activeStage}.");
        }

        return fresh;
    }

    private byte[] ReadButtonReport(byte profile)
    {
        var length = GetTransferLength(ButtonsReportId);
        var grantLength = GetTransferLength(0xA0);
        if (length != 59 || grantLength != 8)
        {
            throw new InvalidDataException(
                $"Tamanhos HID incompatíveis: botões={length}, permissão={grantLength}.");
        }

        Exception? lastError = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Thread.Sleep(100);
                var timeout = 1.0 + 0.5 * attempt;
                var grant = new byte[grantLength];
                grant[0] = 0xA0;
                grant[1] = ButtonsReportId;
                grant[2] = checked((byte)length);
                grant[4] = profile;
                SetFeature(grant);
                Thread.Sleep(250);

                try
                {
                    _ = GetFeature(0xA0, grantLength, timeout);
                }
                catch (IOException)
                {
                    // The grant response is advisory; the button report is authoritative.
                }

                var report = GetFeature(ButtonsReportId, length, timeout);
                // No modo com fio (USB), report[1] pode ser o tamanho total (59) em vez de length + 2 (61).
                if (report[0] != ButtonsReportId ||
                    (report[1] != length && report[1] != length + 2) ||
                    report[2] != profile)
                {
                    throw new InvalidDataException("Resposta de mapeamento de botões inválida.");
                }

                var checksum = report.Skip(3).Take(54).Sum(value => (int)value) & 0xFFFF;
                var reportedChecksum = (report[57] << 8) | report[58];
                if (reportedChecksum != checksum && reportedChecksum != (checksum & 0xFF))
                {
                    throw new InvalidDataException(
                        "A resposta de mapeamento de botões falhou na validação do checksum.");
                }

                return report;
            }
            catch (IOException exception)
            {
                lastError = exception;
            }

            if (attempt < 3)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }

        throw new IOException(
            $"Não foi possível ler o mapeamento de botões do mouse. {lastError?.Message}",
            lastError);
    }

    private static bool OtherButtonSlotsMatch(byte[] before, byte[] after)
    {
        for (var slot = 1; slot <= 18; slot++)
        {
            if (slot == 5)
            {
                continue;
            }

            var offset = 3 + 3 * (slot - 1);
            if (before[offset] != after[offset] ||
                before[offset + 1] != after[offset + 1] ||
                before[offset + 2] != after[offset + 2])
            {
                return false;
            }
        }

        return true;
    }

    private int GetTransferLength(byte reportId)
    {
        if (!_featureLengths.TryGetValue(reportId, out var payloadLength))
        {
            throw new InvalidOperationException(
                $"A interface selecionada não declara o relatório HID 0x{reportId:X2}.");
        }

        return payloadLength + 1;
    }

    private void SetFeature(byte[] report)
    {
        EnsureHandle();
        Exception? lastError = null;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var result = unchecked((uint)Native.IOHIDDeviceSetReport(
                Handle, FeatureReportType, report[0], report, report.Length));
            if (result == Success)
            {
                return;
            }

            lastError = IokitError($"IOHIDDeviceSetReport(0x{report[0]:X2})", result);
            if (result is not (ReportRejected or Timeout))
            {
                break;
            }

            if (attempt < 11)
            {
                Thread.Sleep(Math.Min(50 * (1 << Math.Min(attempt, 4)), 500));
            }
        }

        throw lastError ?? new IOException("A gravação HID falhou sem retornar um erro.");
    }

    private byte[] GetFeature(byte reportId, int length, double timeoutSeconds)
    {
        EnsureHandle();
        if (_runLoopThread is null || _runLoop == IntPtr.Zero)
        {
            // Sem loop de leitura ativo: usa leitura síncrona de feature report,
            // suficiente para configurar DPI, botões e polling rate sem precisar
            // de permissão de Input Monitoring.
            return GetFeatureSync(reportId, length);
        }

        RetireOldReportReads();
        var pending = new PendingReportRead(length);
        lock (_pendingReadsLock)
        {
            _pendingReads.Add(pending);
        }

        var moved = (nint)length;
        var result = unchecked((uint)Native.IOHIDDeviceGetReportWithCallback(
            Handle, FeatureReportType, reportId, pending.BufferPointer, ref moved,
            timeoutSeconds, pending.Callback, IntPtr.Zero));
        if (result != Success)
        {
            pending.Release();
            lock (_pendingReadsLock)
            {
                _pendingReads.Remove(pending);
            }

            throw IokitError($"IOHIDDeviceGetReport(0x{reportId:X2})", result);
        }

        if (!pending.Completed.Wait(TimeSpan.FromSeconds(timeoutSeconds + 0.75)))
        {
            throw new IOException(
                $"IOHIDDeviceGetReport(0x{reportId:X2}) expirou sem resposta do dispositivo.");
        }

        if (pending.Result != Success)
        {
            throw IokitError($"IOHIDDeviceGetReport(0x{reportId:X2})", pending.Result);
        }

        if (pending.Length < length)
        {
            throw new InvalidDataException(
                $"O relatório 0x{reportId:X2} retornou {pending.Length} byte(s), esperados {length}.");
        }

        return (byte[])pending.Buffer.Clone();
    }

    private byte[] GetFeatureSync(byte reportId, int length)
    {
        EnsureHandle();
        var buffer = new byte[length];
        var moved = (nint)length;
        var result = unchecked((uint)Native.IOHIDDeviceGetReport(
            Handle, FeatureReportType, reportId, buffer, ref moved));
        if (result != Success)
        {
            throw IokitError($"IOHIDDeviceGetReport(0x{reportId:X2})", result);
        }
        if (moved == 0)
        {
            throw new InvalidDataException(
                $"O relatório 0x{reportId:X2} não retornou nenhum byte.");
        }
        // Retorna apenas os bytes realmente preenchidos pelo dispositivo.
        // No modo com fio (USB), o macOS pode retornar o payload sem o report ID.
        if (moved < length)
        {
            var trimmed = new byte[moved];
            Array.Copy(buffer, trimmed, moved);
            return trimmed;
        }
        return buffer;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Close();
        Native.CFRelease(Handle);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    private void EnsureHandle()
    {
        if (Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("A interface selecionada não possui um handle IOKit válido.");
        }
    }

    private void StartReportRunLoop()
    {
        if (_runLoopThread is not null)
        {
            return;
        }

        _runLoopError = null;
        _runLoopReady.Reset();
        _runLoopThread = new Thread(ReportRunLoop)
        {
            IsBackground = true,
            Name = "Avalon Mouse HID reports",
        };
        _runLoopThread.Start();
        if (!_runLoopReady.Wait(TimeSpan.FromSeconds(2)))
        {
            StopReportRunLoop();
            throw new IOException("O loop de leitura HID não iniciou a tempo.");
        }

        if (_runLoopError is not null)
        {
            StopReportRunLoop();
            throw new IOException("Falha ao iniciar o loop de leitura HID.", _runLoopError);
        }
    }

    private void ReportRunLoop()
    {
        IntPtr runLoop = IntPtr.Zero;
        IntPtr mode = IntPtr.Zero;
        try
        {
            runLoop = Native.CFRunLoopGetCurrent();
            if (runLoop == IntPtr.Zero)
            {
                throw new IOException("CoreFoundation não criou um run loop.");
            }

            _ = Native.CFRetain(runLoop);
            _runLoop = runLoop;
            mode = CreateString("kCFRunLoopDefaultMode");
            _inputReportBuffer = new byte[64];
            _inputReportBufferPin = GCHandle.Alloc(_inputReportBuffer, GCHandleType.Pinned);
            _inputReportCallback = OnInputReport;
            Native.IOHIDDeviceRegisterInputReportCallback(
                Handle,
                _inputReportBufferPin.AddrOfPinnedObject(),
                _inputReportBuffer.Length,
                _inputReportCallback,
                IntPtr.Zero);
            Native.IOHIDDeviceScheduleWithRunLoop(Handle, runLoop, mode);
            _runLoopReady.Set();
            Native.CFRunLoopRun();
            Native.IOHIDDeviceUnscheduleFromRunLoop(Handle, runLoop, mode);
        }
        catch (Exception exception)
        {
            _runLoopError = exception;
            _runLoopReady.Set();
        }
        finally
        {
            if (mode != IntPtr.Zero)
            {
                Native.CFRelease(mode);
            }

            if (runLoop != IntPtr.Zero)
            {
                Native.CFRelease(runLoop);
            }

            if (_inputReportBufferPin.IsAllocated)
            {
                _inputReportBufferPin.Free();
            }

            _inputReportBuffer = null;
            _inputReportCallback = null;
            _runLoop = IntPtr.Zero;
        }
    }

    private void OnInputReport(IntPtr context, int result, IntPtr sender,
        int reportType, uint reportId, IntPtr report, nint length)
    {
        _ = context;
        _ = sender;
        if (result != Success || reportType != InputReportType ||
            report == IntPtr.Zero || length is < 1 or > 64)
        {
            return;
        }

        var data = new byte[(int)length];
        Marshal.Copy(report, data, 0, data.Length);

        // Detecta pressionamento de botão físico (input reports não-bateria)
        if (reportId != BatteryReportId && data.Length >= 2)
        {
            try
            {
                var buttonId = data[1];
                if (buttonId > 0 && buttonId <= 18)
                {
                    PhysicalButtonPressed?.Invoke(buttonId);
                }
            }
            catch
            {
                // Ignore erros na detecção de botão físico
            }
            return;
        }

        // Só processa relatórios de bateria
        if (data[0] != BatteryReportId)
        {
            var reportWithId = new byte[data.Length + 1];
            reportWithId[0] = (byte)BatteryReportId;
            Buffer.BlockCopy(data, 0, reportWithId, 1, data.Length);
            data = reportWithId;
        }

        if (data.Length != 5)
        {
            return;
        }

        if (data[2] is BatteryMessage or BatteryMessageAlternate)
        {
            var percent = NormalizeBatteryPercent(data[4]);
            Volatile.Write(ref _batteryPercent, percent);
            BatteryLevelChanged?.Invoke(percent);
        }
        else if (data[2] == DpiCycleMessage && data[3] is >= 1 and <= 6)
        {
            DpiStageChanged?.Invoke(data[3]);
        }
    }

    private static int NormalizeBatteryPercent(byte reportedPercent) =>
        reportedPercent <= 10 ? reportedPercent * 10 : reportedPercent;

    private void StopReportRunLoop()
    {
        var runLoop = _runLoop;
        if (runLoop != IntPtr.Zero)
        {
            Native.CFRunLoopStop(runLoop);
        }

        var thread = _runLoopThread;
        if (thread is not null && thread != Thread.CurrentThread)
        {
            _ = thread.Join(TimeSpan.FromSeconds(1.5));
        }

        _runLoopThread = null;
        _runLoopReady.Reset();
        lock (_pendingReadsLock)
        {
            foreach (var pending in _pendingReads)
            {
                pending.Release();
            }

            _pendingReads.Clear();
        }
    }

    private void RetireOldReportReads()
    {
        var horizon = DateTime.UtcNow.AddSeconds(-60);
        lock (_pendingReadsLock)
        {
            for (var index = _pendingReads.Count - 1; index >= 0; index--)
            {
                if (_pendingReads[index].CreatedAt < horizon)
                {
                    _pendingReads[index].Release();
                    _pendingReads.RemoveAt(index);
                }
            }
        }
    }

    private static void EnsureMacOS()
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException(
                "A comunicação HID desta versão está implementada para macOS.");
        }
    }

    private static Dictionary<byte, int> ParseFeatureReportLengths(byte[] descriptor)
    {
        var lengthsInBits = new Dictionary<byte, int>();
        var reportId = (byte)0;
        var reportSize = 0;
        var reportCount = 0;
        var globals = new Stack<(byte ReportId, int ReportSize, int ReportCount)>();

        for (var index = 0; index < descriptor.Length;)
        {
            var prefix = descriptor[index++];
            if (prefix == 0xFE)
            {
                if (index + 2 > descriptor.Length)
                {
                    break;
                }

                var longSize = descriptor[index];
                index += 2 + longSize;
                continue;
            }

            var encodedSize = prefix & 0x03;
            var itemSize = encodedSize == 3 ? 4 : encodedSize;
            if (index + itemSize > descriptor.Length)
            {
                break;
            }

            var itemType = (prefix >> 2) & 0x03;
            var itemTag = (prefix >> 4) & 0x0F;
            uint value = 0;
            for (var part = 0; part < itemSize; part++)
            {
                value |= (uint)descriptor[index + part] << (8 * part);
            }

            index += itemSize;
            if (itemType == 1)
            {
                switch (itemTag)
                {
                    case 7:
                        reportSize = checked((int)value);
                        break;
                    case 8:
                        reportId = checked((byte)value);
                        break;
                    case 9:
                        reportCount = checked((int)value);
                        break;
                    case 10:
                        globals.Push((reportId, reportSize, reportCount));
                        break;
                    case 11 when globals.Count > 0:
                        (reportId, reportSize, reportCount) = globals.Pop();
                        break;
                }
            }
            else if (itemType == 0 && itemTag == 11 && reportId != 0)
            {
                lengthsInBits.TryGetValue(reportId, out var currentBits);
                lengthsInBits[reportId] = checked(currentBits + reportSize * reportCount);
            }
        }

        return lengthsInBits.ToDictionary(
            pair => pair.Key,
            pair => (pair.Value + 7) / 8);
    }

    private static string? ReadStringProperty(IntPtr device, string propertyName)
    {
        var key = CreateString(propertyName);
        try
        {
            var value = Native.IOHIDDeviceGetProperty(device, key);
            if (value == IntPtr.Zero)
            {
                return null;
            }

            var buffer = new byte[1024];
            if (!Native.CFStringGetCString(value, buffer, buffer.Length, 0x08000100))
            {
                return null;
            }

            var terminator = Array.IndexOf(buffer, (byte)0);
            return Encoding.UTF8.GetString(buffer, 0, terminator < 0 ? buffer.Length : terminator);
        }
        finally
        {
            Native.CFRelease(key);
        }
    }

    private static int ReadNumberProperty(IntPtr device, string propertyName)
    {
        var key = CreateString(propertyName);
        try
        {
            var value = Native.IOHIDDeviceGetProperty(device, key);
            if (value == IntPtr.Zero ||
                !Native.CFNumberGetValue(value, 3, out var number))
            {
                return 0;
            }

            return number;
        }
        finally
        {
            Native.CFRelease(key);
        }
    }

    private static byte[] ReadDataProperty(IntPtr device, string propertyName)
    {
        var key = CreateString(propertyName);
        try
        {
            var value = Native.IOHIDDeviceGetProperty(device, key);
            if (value == IntPtr.Zero)
            {
                return [];
            }

            var length = checked((int)Native.CFDataGetLength(value));
            var pointer = Native.CFDataGetBytePtr(value);
            if (length <= 0 || pointer == IntPtr.Zero)
            {
                return [];
            }

            var data = new byte[length];
            Marshal.Copy(pointer, data, 0, length);
            return data;
        }
        finally
        {
            Native.CFRelease(key);
        }
    }

    private static IntPtr CreateString(string value) =>
        Native.CFStringCreateWithCString(IntPtr.Zero, value, 0x08000100);

    private static IOException IokitError(string operation, uint code)
    {
        var detail = code switch
        {
            0xE00002E2 => "macOS bloqueou o acesso HID. Habilite o monitoramento de entrada para o app.",
            0xE00002C5 => "a interface HID já está em uso.",
            0xE00002D6 => "o dispositivo não respondeu; verifique se o mouse está ligado e conectado.",
            0xE0005000 => "o firmware rejeitou o relatório ou o link está ocupado.",
            _ => "erro IOKit 0x" + code.ToString("X8"),
        };
        return new IOException($"{operation} falhou (0x{code:X8}): {detail}");
    }

    private sealed class PendingReportRead
    {
        private readonly GCHandle _bufferPin;

        public PendingReportRead(int length)
        {
            Buffer = new byte[length];
            _bufferPin = GCHandle.Alloc(Buffer, GCHandleType.Pinned);
            Callback = Complete;
        }

        public byte[] Buffer { get; }
        public IntPtr BufferPointer => _bufferPin.AddrOfPinnedObject();
        public Native.IoHidReportCallback Callback { get; }
        public ManualResetEventSlim Completed { get; } = new();
        public DateTime CreatedAt { get; } = DateTime.UtcNow;
        public uint Result { get; private set; }
        public int Length { get; private set; }

        private void Complete(IntPtr context, int result, IntPtr sender, int reportType,
            uint reportId, IntPtr report, nint length)
        {
            _ = context;
            _ = sender;
            _ = reportType;
            _ = reportId;
            Result = unchecked((uint)result);
            Length = checked((int)Math.Clamp(length, 0, Buffer.Length));
            if (Length > 0)
            {
                Marshal.Copy(report, Buffer, 0, Length);
            }

            Completed.Set();
        }

        public void Release()
        {
            if (_bufferPin.IsAllocated)
            {
                _bufferPin.Free();
            }
        }
    }

    private static class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void IoHidReportCallback(
            IntPtr context, int result, IntPtr sender, int reportType,
            uint reportId, IntPtr report, nint length);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern IntPtr IOServiceMatching(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOServiceGetMatchingServices(
            uint masterPort, IntPtr matching, out uint iterator);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern uint IOIteratorNext(uint iterator);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOObjectRelease(uint value);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern IntPtr IOHIDDeviceCreate(IntPtr allocator, uint service);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern IntPtr IOHIDDeviceGetProperty(IntPtr device, IntPtr key);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOHIDDeviceOpen(IntPtr device, uint options);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOHIDDeviceClose(IntPtr device, uint options);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOHIDDeviceGetReportWithCallback(
            IntPtr device, int reportType, nint reportId, IntPtr report,
            ref nint reportLength, double timeout, IoHidReportCallback callback,
            IntPtr context);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOHIDDeviceSetReport(
            IntPtr device, int reportType, nint reportId, [In] byte[] report, nint reportLength);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern int IOHIDDeviceGetReport(
            IntPtr device, int reportType, nint reportId, [Out] byte[] report, ref nint reportLength);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern IntPtr CFStringCreateWithCString(
            IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern IntPtr CFNumberCreate(IntPtr allocator, int numberType, ref int value);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern void CFRelease(IntPtr value);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern IntPtr CFRetain(IntPtr value);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern IntPtr CFRunLoopGetCurrent();

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern void CFRunLoopRun();

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern void CFRunLoopStop(IntPtr runLoop);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool CFNumberGetValue(IntPtr number, int numberType, out int value);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool CFStringGetCString(
            IntPtr value, [Out] byte[] buffer, nint bufferSize, uint encoding);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern nint CFDataGetLength(IntPtr data);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static extern IntPtr CFDataGetBytePtr(IntPtr data);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern void IOHIDDeviceScheduleWithRunLoop(
            IntPtr device, IntPtr runLoop, IntPtr mode);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern void IOHIDDeviceUnscheduleFromRunLoop(
            IntPtr device, IntPtr runLoop, IntPtr mode);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        internal static extern void IOHIDDeviceRegisterInputReportCallback(
            IntPtr device, IntPtr report, nint reportLength,
            IoHidReportCallback callback, IntPtr context);
    }
}
