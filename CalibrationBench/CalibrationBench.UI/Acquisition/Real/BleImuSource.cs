using System;
using System.Collections.Generic;
using System.Threading;
using Wit.Bluetooth.WinBlue.Interface;
using Wit.Bluetooth.WinBlue.Utils;
using Wit.SDK.Device.Device.Device.DKey;
using Wit.SDK.Modular.Sensor.Modular.DataProcessor.Constant;
using Wit.SDK.Modular.WitSensorApi.Modular.BWT901BLE;

namespace CalibrationBench.UI.Acquisition.Real
{
    /// <summary>
    /// BWT901BLE 蓝牙 IMU 驱动：复用 dsat.Shared 的 <see cref="WinBlueFactory"/> + <see cref="Bwt901ble"/>，
    /// 与 dsat 主程序的蓝牙采集链路一致，是已多次跑通的真实实现，非骨架。
    /// Open() 扫描并连接名称匹配的 BWT901，OnRecord 回调缓存最新读数；ReadLatest() 取缓存。
    /// </summary>
    public sealed class BleImuSource : IImuSource
    {
        private readonly string _nameFilter;
        private readonly int _scanTimeoutMs;
        private readonly IWinBlueManager _bluetoothManager;
        private readonly Dictionary<string, Bwt901ble> _foundDevices = new Dictionary<string, Bwt901ble>();
        private readonly object _lock = new object();
        private volatile ImuReading _latest;
        private bool _opened;

        /// <param name="nameFilter">设备名称关键字(如 "WT901BLE68")。</param>
        /// <param name="scanTimeoutMs">扫描等待超时(ms)。</param>
        public BleImuSource(string nameFilter, int scanTimeoutMs = 8000)
        {
            _nameFilter = nameFilter;
            _scanTimeoutMs = scanTimeoutMs;
            _bluetoothManager = WinBlueFactory.GetInstance();
        }

        public void Open()
        {
            if (_opened) return;

            _foundDevices.Clear();
            _bluetoothManager.OnDeviceFound -= OnDeviceFound;
            _bluetoothManager.OnDeviceFound += OnDeviceFound;
            _bluetoothManager.StartScan();

            // 等待首个匹配设备出现(扫描是异步回调)
            int waited = 0;
            while (waited < _scanTimeoutMs)
            {
                lock (_lock)
                {
                    if (_foundDevices.Count > 0)
                    {
                        _opened = true;
                        return;
                    }
                }
                Thread.Sleep(100);
                waited += 100;
            }

            _bluetoothManager.OnDeviceFound -= OnDeviceFound;
            _bluetoothManager.StopScan();
            throw new InvalidOperationException(
                "未搜索到蓝牙 IMU(名称含 '" + _nameFilter + "')，请检查蓝牙是否开启。");
        }

        private void OnDeviceFound(string mac, string deviceName)
        {
            if (deviceName == null || !deviceName.Contains(_nameFilter)) return;
            lock (_lock)
            {
                if (_foundDevices.ContainsKey(mac)) return;
                var device = new Bwt901ble(mac, deviceName);
                _foundDevices.Add(mac, device);
                device.Open();
                device.OnRecord += OnRecord;
            }
        }

        private void OnRecord(Bwt901ble device)
        {
            _latest = new ImuReading
            {
                AngleXDeg = P(device, WitSensorKey.AngleX),
                AngleYDeg = P(device, WitSensorKey.AngleY),
                AngleZDeg = P(device, WitSensorKey.AngleZ),
                AccX = P(device, WitSensorKey.AccX),
                AccY = P(device, WitSensorKey.AccY),
                AccZ = P(device, WitSensorKey.AccZ),
                GyroX = P(device, WitSensorKey.AsX),
                GyroY = P(device, WitSensorKey.AsY),
                GyroZ = P(device, WitSensorKey.AsZ),
                Timestamp = DateTime.Now
            };
        }

        private static double P(Bwt901ble d, DoubleKey key)
        {
            return d.GetDeviceData(key) ?? 0;
        }

        public ImuReading ReadLatest()
        {
            var l = _latest;
            if (l == null) throw new InvalidOperationException("尚未收到 IMU 数据(检查连接/稳态)。");
            return l;
        }

        public void Dispose()
        {
            if (!_opened) return;
            _bluetoothManager.OnDeviceFound -= OnDeviceFound;
            _bluetoothManager.StopScan();
            lock (_lock)
            {
                foreach (var kv in _foundDevices)
                {
                    try { kv.Value.Close(); } catch { }
                }
                _foundDevices.Clear();
            }
            _opened = false;
        }
    }
}
