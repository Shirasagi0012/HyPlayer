#nullable enable
using System;
using System.Diagnostics;
using HyPlayer.Platform.SystemServices;
using Windows.System.Power;

namespace HyPlayer.WinDesktop.SystemServices;

/// <summary>
/// Bridges <see cref="PowerManager" /> energy-saver and battery states to <see cref="IPowerMonitorService" />.
/// </summary>
public sealed class WindowsPowerMonitorService : IPowerMonitorService
{
    private readonly object _gate = new();
    private bool _started;

    public bool IsSupported => true;

    public bool IsPowerSaving
    {
        get
        {
            try
            {
                if (PowerManager.EnergySaverStatus == EnergySaverStatus.On)
                    return true;

                return PowerManager.BatteryStatus == BatteryStatus.Discharging &&
                       PowerManager.PowerSupplyStatus == PowerSupplyStatus.NotPresent;
            }
            catch
            {
                return false;
            }
        }
    }

    public string PowerSavingReason
    {
        get
        {
            try
            {
                return PowerManager.EnergySaverStatus == EnergySaverStatus.On
                    ? "Windows 已开启节能模式"
                    : "设备正在使用电池供电";
            }
            catch
            {
                return "设备正在使用节能模式";
            }
        }
    }

    public event Action? PowerStateChanged;

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            try
            {
                PowerManager.EnergySaverStatusChanged += OnPowerStatusChanged;
                PowerManager.PowerSupplyStatusChanged += OnPowerStatusChanged;
                PowerManager.BatteryStatusChanged += OnPowerStatusChanged;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Windows PowerManager subscription failed: {ex.Message}");
                _started = false;
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            try
            {
                PowerManager.EnergySaverStatusChanged -= OnPowerStatusChanged;
                PowerManager.PowerSupplyStatusChanged -= OnPowerStatusChanged;
                PowerManager.BatteryStatusChanged -= OnPowerStatusChanged;
            }
            catch
            {
            }
        }
    }

    private void OnPowerStatusChanged(object? sender, object args) => PowerStateChanged?.Invoke();
}
