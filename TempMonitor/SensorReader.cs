using LibreHardwareMonitor.Hardware;

namespace TempMonitor;

public readonly record struct Snapshot(
    string CpuName, float? CpuTemp, float? CpuMaxCore, float? CpuLoad, float? CpuPower,
    string GpuName, float? GpuTemp, float? GpuHotSpot, float? GpuLoad, float? GpuPower);

/// <summary>
/// Polls CPU and GPU sensors on a dedicated background thread. LibreHardwareMonitor objects are
/// only ever touched from that thread; results are posted to the UI thread as immutable snapshots.
/// </summary>
public sealed class SensorReader : IDisposable
{
    private readonly SynchronizationContext _ui;
    private readonly Action<Snapshot> _onSnapshot;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stop;
    private volatile int _intervalMs;

    private Computer? _computer;
    private IHardware? _cpu, _gpu;
    private ISensor? _cpuTemp, _cpuMaxCore, _cpuLoad, _cpuPower;
    private ISensor? _gpuTemp, _gpuHotSpot, _gpuLoad, _gpuPower;

    public SensorReader(int intervalMs, Action<Snapshot> onSnapshot)
    {
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Create on the UI thread.");
        _onSnapshot = onSnapshot;
        _intervalMs = intervalMs;
        _thread = new Thread(Run) { IsBackground = true, Name = "SensorReader", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public int IntervalMs
    {
        get => _intervalMs;
        set { _intervalMs = value; _wake.Set(); }
    }

    private void Run()
    {
        try
        {
            _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            _computer.Open();
            _cpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            _gpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
                ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd)
                ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel);
        }
        catch
        {
            // Leave hardware null; snapshots will report missing values.
        }

        while (!_stop)
        {
            Snapshot snap;
            try
            {
                snap = Read();
            }
            catch
            {
                snap = new Snapshot(_cpu?.Name ?? "CPU", null, null, null, null, _gpu?.Name ?? "GPU", null, null, null, null);
            }
            _ui.Post(_ => _onSnapshot(snap), null);
            _wake.WaitOne(_intervalMs);
        }

        try { _computer?.Close(); } catch { }
    }

    private Snapshot Read()
    {
        _cpu?.Update();
        _gpu?.Update();

        if (_cpu != null && _cpuTemp == null)
        {
            _cpuTemp = Find(_cpu, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core Max", "Core Average")
                ?? _cpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);
            _cpuMaxCore = Find(_cpu, SensorType.Temperature, "Core Max");
            _cpuLoad = Find(_cpu, SensorType.Load, "CPU Total");
            _cpuPower = Find(_cpu, SensorType.Power, "CPU Package");
        }
        if (_gpu != null && _gpuTemp == null)
        {
            _gpuTemp = Find(_gpu, SensorType.Temperature, "GPU Core")
                ?? _gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);
            _gpuHotSpot = Find(_gpu, SensorType.Temperature, "GPU Hot Spot");
            _gpuLoad = Find(_gpu, SensorType.Load, "GPU Core", "D3D 3D");
            _gpuPower = Find(_gpu, SensorType.Power, "GPU Package", "GPU Power")
                ?? _gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power);
        }

        return new Snapshot(
            _cpu?.Name ?? "CPU", Valid(_cpuTemp), Valid(_cpuMaxCore), _cpuLoad?.Value, _cpuPower?.Value,
            _gpu?.Name ?? "GPU", Valid(_gpuTemp), Valid(_gpuHotSpot), _gpuLoad?.Value, _gpuPower?.Value);
    }

    private static float? Valid(ISensor? s)
    {
        var v = s?.Value;
        return v is > 0 and < 150 ? v : null;
    }

    private static ISensor? Find(IHardware hw, SensorType type, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var s in hw.Sensors)
            {
                if (s.SensorType == type && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                    return s;
            }
        }
        return null;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(3000);
        _wake.Dispose();
    }
}
