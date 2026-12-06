namespace AvalonMouse;

internal sealed class MouseDpiSettings
{
    private static readonly byte[] SensorTable =
    [
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0E, 0x0F, 0x10, 0x11, 0x12,
        0x13, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x20, 0x22, 0x23, 0x24, 0x25,
        0x26, 0x27, 0x29, 0x2A, 0x2B, 0x2C, 0x2D, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x36, 0x37, 0x38,
        0x39, 0x3A, 0x3B, 0x3D, 0x3E, 0x3F, 0x40, 0x41, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x4A, 0x4B,
        0x4C, 0x4D, 0x4E, 0x4F, 0x51, 0x52, 0x53, 0x54, 0x55, 0x57, 0x58, 0x59, 0x5A, 0x5B, 0x5C, 0x5E,
        0x5F, 0x60, 0x61, 0x62, 0x63, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6B, 0x6C, 0x6D, 0x6E, 0x6F, 0x70,
        0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x79, 0x7A, 0x7B, 0x7C, 0x7D, 0x7F, 0x80, 0x81, 0x82, 0x83,
        0x84, 0x86, 0x87, 0x88, 0x89, 0x8A, 0x8B, 0x8D, 0x8E, 0x8F, 0x90, 0x91, 0x93, 0x94, 0x95, 0x96,
        0x97, 0x98, 0x9A, 0x9B, 0x9C, 0x9D, 0x9E, 0x9F, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA7, 0xA8, 0xA9,
        0xAA, 0xAB, 0xAC, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBB, 0xBC,
        0xBD, 0xBE, 0xBF, 0xC0, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC9, 0xCA, 0xCB, 0xCC, 0xCD, 0xCF,
        0xD0, 0xD1, 0xD2, 0xD3, 0xD4, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xDB, 0xDD, 0xDE, 0xDF, 0xE0, 0xE1,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xEA, 0xEB, 0x76, 0x77, 0x79, 0x7A, 0x7B, 0x7C, 0x7D, 0x7F,
        0x80, 0x81, 0x82, 0x83, 0x84, 0x86, 0x87, 0x88, 0x89, 0x8A, 0x8B, 0x8D,
    ];

    private readonly byte[] _report;
    private readonly int[] _stages;
    private readonly int[] _originalStages;

    private MouseDpiSettings(byte[] report, int[] stages, int currentStage)
    {
        _report = report;
        _stages = stages;
        _originalStages = (int[])stages.Clone();
        CurrentStage = currentStage;
    }

    public int CurrentStage { get; private set; }

    public int GetStageDpi(int stage) => _stages[StageIndex(stage)];

    public (byte Red, byte Green, byte Blue) GetStageColor(int stage)
    {
        var offset = 25 + StageIndex(stage) * 3;
        return (_report[offset], _report[offset + 1], _report[offset + 2]);
    }

    public int[] GetStageValues() => (int[])_stages.Clone();

    public (byte Red, byte Green, byte Blue)[] GetStageColors() =>
        Enumerable.Range(1, 6).Select(GetStageColor).ToArray();

    public void SetStageDpi(int stage, int dpi)
    {
        if (dpi is < 100 or > 20000)
        {
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI deve estar entre 100 e 20000.");
        }

        _stages[StageIndex(stage)] = SnapToSupportedDpi(dpi);
    }

    public void SetStageColor(int stage, byte red, byte green, byte blue)
    {
        var offset = 25 + StageIndex(stage) * 3;
        _report[offset] = red;
        _report[offset + 1] = green;
        _report[offset + 2] = blue;
    }

    public void SelectStage(int stage) => CurrentStage = stage;

    public byte[] BuildReport(IEnumerable<int> stageValues, int activeStage)
    {
        var values = stageValues.ToArray();
        if (values.Length != 6)
        {
            throw new ArgumentException("São necessários seis níveis de DPI.", nameof(stageValues));
        }

        if (activeStage is < 1 or > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(activeStage));
        }

        var report = (byte[])_report.Clone();
        var doubleMask = report[6];
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] == _originalStages[index])
            {
                continue;
            }

            if (values[index] is < 100 or > 20000)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(stageValues), "Cada nível deve estar entre 100 e 20000 DPI.");
            }

            var (x, y, isDouble) = EncodeDpi(SnapToSupportedDpi(values[index]));
            report[8 + index] = x;
            report[16 + index] = y;
            doubleMask = isDouble
                ? (byte)(doubleMask | 1 << index)
                : (byte)(doubleMask & ~(1 << index));
        }

        report[5] = 0x3F;
        report[6] = doubleMask;
        report[24] = (byte)activeStage;
        report[1] = 0x36;
        var checksum = report.Skip(3).Take(47).Sum(value => (int)value) & 0xFFFF;
        report[50] = (byte)(checksum >> 8);
        report[51] = (byte)checksum;
        return report;
    }

    public static MouseDpiSettings Parse(byte[] report)
    {
        // O IOHIDDeviceGetReport síncrono pode retornar os dados com ou sem o
        // report ID (0x04) como primeiro byte, dependendo do modo de conexão
        // (receptor 2.4G vs cabo USB). Aceitar ambos os formatos.
        var data = NormalizeReport(report);

        if (data.Length != 52 || data[0] != 0x04 || data[1] is not (52 or 54))
        {
            throw new InvalidDataException("Resposta DPI inválida ou desatualizada.");
        }

        var expected = (data[50] << 8) | data[51];
        var actual = data.Skip(3).Take(47).Sum(value => (int)value) & 0xFFFF;
        if (expected != actual)
        {
            throw new InvalidDataException("A resposta DPI falhou na validação do checksum.");
        }

        var stages = new int[6];
        for (var index = 0; index < stages.Length; index++)
        {
            var y = data[16 + index];
            var x = data[8 + index];
            var isDouble = (data[6] & (1 << index)) != 0;
            var tableIndex = Array.IndexOf(SensorTable, x);
            var dpi = y switch
            {
                0 => tableIndex >= 0 ? tableIndex * 50 + 50 : 50,
                1 => tableIndex >= 0 ? tableIndex * 100 + 100 : 100,
                _ => 10100 + ((((y << 8) | x) - 199) * 100),
            };
            if (isDouble)
            {
                dpi = x == 0xEB && y == 1 ? 20100 : dpi * 2;
            }

            stages[index] = Math.Clamp(dpi, 0, 26000);
        }

        var currentStage = data[24] is >= 1 and <= 6 ? data[24] : 1;
        return new MouseDpiSettings((byte[])data.Clone(), stages, currentStage);
    }

    /// <summary>
    /// Normaliza o relatório bruto para garantir que tenha o report ID (0x04)
    /// como primeiro byte. Se os dados vierem sem prefixo (51 bytes começando
    /// com 0x36), adiciona o prefixo e ajusta o tamanho.
    /// </summary>
    private static byte[] NormalizeReport(byte[] report)
    {
        // Já está no formato esperado: 52 bytes, começa com 0x04, 54
        if (report.Length == 52 && report[0] == 0x04 && report[1] == 54)
        {
            return report;
        }

        // Sem prefixo de report ID: 51 bytes, começa com 0x36 (tamanho)
        if (report.Length == 51 && report[0] == 54)
        {
            var data = new byte[52];
            data[0] = 0x04;
            data[1] = 54;
            Array.Copy(report, 1, data, 2, report.Length - 1);
            return data;
        }

        // Talvez tenha 52 bytes mas o report ID esteja em outra posição
        // ou o formato seja completamente diferente
        return report;
    }

    public static int SnapToSupportedDpi(int dpi)
    {
        var step = dpi <= 10000 ? 50 : 100;
        return Math.Clamp(
            100 + (int)Math.Round((dpi - 100) / (double)step, MidpointRounding.AwayFromZero) * step,
            100,
            20000);
    }

    private static (byte X, byte Y, bool IsDouble) EncodeDpi(int dpi)
    {
        var isDouble = dpi > 10000;
        var target = isDouble ? (dpi + 1) / 2 : dpi;
        int index;
        byte y;
        if (target > 5000 && target % 100 == 0)
        {
            index = target / 100 - 1;
            y = 1;
        }
        else
        {
            index = (target - 50) / 50;
            y = 0;
        }

        if ((uint)index >= SensorTable.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI não representável pelo sensor.");
        }

        return (SensorTable[index], y, isDouble);
    }

    private static int StageIndex(int stage)
    {
        if (stage is < 1 or > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(stage));
        }

        return stage - 1;
    }
}
