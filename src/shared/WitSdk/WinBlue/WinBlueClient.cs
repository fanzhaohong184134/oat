using System;
using System.Diagnostics;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Security.Cryptography;
using Wit.Bluetooth.Utils;
using Wit.Bluetooth.WinBlue.Entity;
using Wit.Bluetooth.WinBlue.Enums;
using Wit.Bluetooth.WinBlue.Interface;
using Wit.Bluetooth.WinBlue.Utils;

namespace Wit.Bluetooth.WinBlue
{
    /// <summary>
    /// 蓝牙连接器
    /// </summary>
    public class WinBlueClient
    {
        // 蓝牙管理器
        public IWinBlueManager bluetoothManager = null;

        // 存储检测到的主服务。
        public GattDeviceService CurrentService { get; set; }

        // 蓝牙设备。
        public BluetoothLEDevice BluetoothDevice { get; set; }

        // 存储检测到的写特征对象。
        public GattCharacteristic CurrentWriteCharacteristic { get; set; }

        // 存储检测到的通知特征对象。
        public GattCharacteristic CurrentNotifyCharacteristic { get; set; }

        // 写特征是否已发现（供 UI 诊断显示）
        public bool WriteCharacteristicReady => CurrentWriteCharacteristic != null;

        // 通知特征是否已发现并启用（供 UI 诊断显示）
        public bool NotifyCharacteristicReady => CurrentNotifyCharacteristic != null;

        // ── 数据链路计数器（供 UI 诊断定位断点）──
        public long WriteOkCount;      // WriteValueAsync 成功次数
        public long WriteFailCount;     // WriteValueAsync 失败/丢弃次数
        public long NotifyCount;        // 设备通知到达次数
        public string CccdStatus = "未启用";   // CCCD 启用通知的实际结果

        // 定义一个委托
        public delegate void ReceiveDataDelegate(BluetoothEvent type, string mac, byte[] data = null);

        // 定义一个事件
        public event ReceiveDataDelegate OnReceive;

        /// <summary>
        /// 是否连接蓝牙
        /// </summary>
        public bool IsConnect = false;

        // 配置
        private WinBleOption Config;

        /// <summary>是否已释放（释放后不再重试、不再回调）。</summary>
        private volatile bool _disposed;

        /// <summary>特征获取失败时的最大重试次数（原来是无界递归）。</summary>
        private const int MaxRetryCount = 20;

        /// <summary>重试退避间隔(ms)。</summary>
        private const int RetryDelayMs = 100;

        /// <summary>当前连续重试次数。</summary>
        private int _retryCount;

        // 特性通知类型通知启用
        private const GattClientCharacteristicConfigurationDescriptorValue CHARACTERISTIC_NOTIFICATION_TYPE =
            GattClientCharacteristicConfigurationDescriptorValue.Notify;

        /// <summary>BLE 连接层追踪：追加到 %LOCALAPPDATA%\Wit\dsat\ble_trace.log。</summary>
        private static void BleTrace(string step)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Wit", "dsat");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "ble_trace.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " [BLE] " + step + "\n");
            }
            catch { }
        }

        /// <summary>
        /// 构造
        /// </summary>
        /// <param name="config"></param>
        public WinBlueClient(WinBleOption config)
        {
            Config = config;
            bluetoothManager = WinBlueFactory.GetInstance();
        }

        /// <summary>
        /// 按MAC地址直接组装设备ID查找设备
        /// </summary>
        public void Connect()
        {
            System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient.Connect() called, mac=" + Config.Mac);
            BluetoothDevice = bluetoothManager.GetDevice(Config.Mac);
            if (BluetoothDevice == null)
            {
                System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient.Connect() GetDevice returned null");
                OnReceive?.Invoke(BluetoothEvent.Disconnected, Config.Mac);
                return;
            }

            // 连接状态改变事件
            BluetoothDevice.ConnectionStatusChanged -= CurrentDevice_ConnectionStatusChanged;
            BluetoothDevice.ConnectionStatusChanged += CurrentDevice_ConnectionStatusChanged;
            Guid guid = new Guid(Config.ServiceGuid);

            // 连接中
            OnReceive?.Invoke(BluetoothEvent.Connecting, Config.Mac);

            BluetoothDevice.GetGattServicesForUuidAsync(guid).Completed = (asyncInfo, asyncStatus) =>
            {
                if (asyncStatus == AsyncStatus.Completed)
                {
                    try
                    {
                        GattDeviceServicesResult result = asyncInfo.GetResults();
                        if (result.Services.Count > 0)
                        {
                            System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient GATT services found: " + result.Services.Count);
                            CurrentService = result.Services[0];
                            if (CurrentService != null)
                            {
                                GetCurrentWriteCharacteristic();
                                GetCurrentNotifyCharacteristic();
                            }
                            IsConnect = true;
                        }
                        else
                        {
                            System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient GATT services count = 0");
                        }
                    }
                    catch (Exception e)
                    {
                        System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient GATT exception: " + e.Message);
                    }
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient GATT async status = " + asyncStatus);
                }
            };
        }

        /// <summary>
        /// 连接状态改变事件
        /// </summary>
        private void CurrentDevice_ConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Connected)
            {
                OnReceive?.Invoke(BluetoothEvent.Connected, Config.Mac);
            }
            else
            {
                OnReceive?.Invoke(BluetoothEvent.Disconnected, Config.Mac);
            }
        }

        /// <summary>
        /// 设置写特征对象。
        /// </summary>
        public void GetCurrentWriteCharacteristic()
        {
            if (CurrentService == null) return;
            if (_disposed) return;
            Guid guid = new Guid(Config.WriteGuid);

            CurrentService.GetCharacteristicsForUuidAsync(guid).Completed = (asyncInfo, asyncStatus) =>
            {
                if (asyncStatus == AsyncStatus.Completed)
                {
                    GattCharacteristicsResult result = asyncInfo.GetResults();
                    if (result.Characteristics.Count > 0)
                    {
                        CurrentWriteCharacteristic = result.Characteristics[0];
                        System.Diagnostics.Debug.WriteLine("[BLE] WriteCharacteristic found");
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine("[BLE] WriteCharacteristic not found, will retry");
                        // 设备可能尚未就绪：有限次重试（原来是无界递归，设备不在附近时自旋不退）
                        ScheduleRetry(GetCurrentWriteCharacteristic, "write");
                    }
                }
            };
        }

        /// <summary>
        /// 设置通知特征对象。
        /// </summary>
        public void GetCurrentNotifyCharacteristic()
        {
            if (CurrentService == null) return;
            if (_disposed) return;
            Guid guid = new Guid(Config.NotifyGuid);
            CurrentService.GetCharacteristicsForUuidAsync(guid).Completed = (asyncInfo, asyncStatus) =>
            {
                if (asyncStatus == AsyncStatus.Completed)
                {
                    GattCharacteristicsResult result = asyncInfo.GetResults();
                    if (result.Characteristics.Count > 0)
                    {
                        CurrentNotifyCharacteristic = result.Characteristics[0];
                        CurrentNotifyCharacteristic.ProtectionLevel = GattProtectionLevel.Plain;
                        CurrentNotifyCharacteristic.ValueChanged += Characteristic_ValueChanged;
                        EnableNotifications(CurrentNotifyCharacteristic);
                        System.Diagnostics.Debug.WriteLine("[BLE] NotifyCharacteristic found + notifications enabled");
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine("[BLE] NotifyCharacteristic not found, will retry");
                        OnReceive?.Invoke(BluetoothEvent.Connecting, Config.Mac);
                        ScheduleRetry(GetCurrentNotifyCharacteristic, "notify");
                    }
                }
            };
        }

        /// <summary>
        /// 有限次重试：超过上限或已释放则放弃，避免无界递归导致进程无法退出。
        /// </summary>
        private void ScheduleRetry(Action action, string tag)
        {
            if (_disposed) return;
            if (_retryCount >= MaxRetryCount)
            {
                Debug.WriteLine("[WinBlueClient] 特征 " + tag + " 重试次数已达上限，放弃。");
                _retryCount = 0;
                return;
            }

            _retryCount++;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                // 退避，避免设备不可用时高频自旋
                Thread.Sleep(RetryDelayMs);
                if (_disposed) return;
                action();
            });
        }

        /// <summary>
        /// 特征值改变事件
        /// </summary>
        private void Characteristic_ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            System.Threading.Interlocked.Increment(ref NotifyCount);
            if (!IsConnect) return;
            byte[] data;
            CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out data);
            BleTrace("ValueChanged len=" + (data == null ? 0 : data.Length) + " head=" + (data != null && data.Length >= 2 ? data[0].ToString("X2") + "," + data[1].ToString("X2") : "?"));
            if (sender != null)
            {
                string mac = MacUtils.DeviceIdToMac(sender.Service.Device.DeviceId);
                OnReceive?.Invoke(BluetoothEvent.Data, mac, data);
            }
        }

        /// <summary>
        /// 设置特征对象为接收通知对象
        /// </summary>
        public void EnableNotifications(GattCharacteristic characteristic)
        {
            if (characteristic == null) return;
            if (_disposed) return;
            // 注意：不要用线程池派发 CCCD 写，也不要在旁边挂 Sleep(3000) 超时监控。
            // 那些线程池任务会长期占死工作线程，与读线程的 SendData（同样走线程池）抢线程，
            // 导致读线程被拖住、收=0、AccX 永远等待数据（即"读数界面卡死"）。
            // 这里恢复为 adj 分支验证过的直接调用方式。
            BleTrace("EnableNotifications called");
            characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(CHARACTERISTIC_NOTIFICATION_TYPE).Completed = (asyncInfo, asyncStatus) =>
            {
                BleTrace("CCCD callback asyncStatus=" + asyncStatus);
                if (asyncStatus == AsyncStatus.Completed)
                {
                    GattCommunicationStatus status = asyncInfo.GetResults();
                    CccdStatus = status.ToString();
                    if (status == GattCommunicationStatus.Unreachable)
                    {
                        OnReceive?.Invoke(BluetoothEvent.Connecting, Config.Mac);
                        // 有限次重试（原来是无界递归自旋）
                        ScheduleRetry(() => EnableNotifications(CurrentNotifyCharacteristic), "notify-enable");
                        return;
                    }
                    OnReceive?.Invoke(BluetoothEvent.Connecting, Config.Mac);
                }
                else
                {
                    CccdStatus = "async:" + asyncStatus;
                }
            };
        }

        /// <summary>
        /// 写出数据
        /// </summary>
        public void Write(byte[] data)
        {
            if (CurrentWriteCharacteristic != null)
            {
                BleTrace("Write called cmd=" + (data != null && data.Length >= 4 ? data[2].ToString("X2") : "?"));
                _ = CurrentWriteCharacteristic.WriteValueAsync(
                    CryptographicBuffer.CreateFromByteArray(data),
                    GattWriteOption.WriteWithResponse).Completed = (info, status) =>
                    {
                        BleTrace("Write completed status=" + status);
                        if (status == AsyncStatus.Completed
                            && info.GetResults() == GattCommunicationStatus.Success)
                            System.Threading.Interlocked.Increment(ref WriteOkCount);
                        else
                            System.Threading.Interlocked.Increment(ref WriteFailCount);
                    };
            }
            else
            {
                System.Threading.Interlocked.Increment(ref WriteFailCount);
                System.Diagnostics.Debug.WriteLine("[BLE] WinBlueClient.Write dropped: CurrentWriteCharacteristic is null");
            }
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public void Disconnect()
        {
            IsConnect = false;

            // 停止通知订阅，避免释放后仍有回调进入
            try
            {
                if (CurrentNotifyCharacteristic != null)
                {
                    CurrentNotifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                }
            }
            catch { }
        }

        /// <summary>
        /// 销毁
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IsConnect = false;

            if (CurrentNotifyCharacteristic != null)
            {
                try { CurrentNotifyCharacteristic.ValueChanged -= Characteristic_ValueChanged; } catch { }
                CurrentNotifyCharacteristic = null;
            }

            if (BluetoothDevice != null)
            {
                try { BluetoothDevice.ConnectionStatusChanged -= CurrentDevice_ConnectionStatusChanged; } catch { }
            }

            CurrentService?.Dispose();
            BluetoothDevice?.Dispose();
            BluetoothDevice = null;
            CurrentService = null;
            CurrentWriteCharacteristic = null;
            CurrentNotifyCharacteristic = null;
        }

        /// <summary>
        /// 程序关闭时
        /// </summary>
        ~WinBlueClient()
        {
            Dispose();
        }
    }
}
