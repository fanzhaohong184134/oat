using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Wit.SDK.Device.Device.Device.DKey;
using Wit.SDK.Modular.Sensor.Modular.DataProcessor.Interface;
using Wit.SDK.Sensor.Device;
using Wit.SDK.Sensor.Device.Constant;

namespace Wit.SDK.Modular.Sensor.Device
{

    /// <summary>
    /// 设备数据源操作
    /// </summary>
    public class DeviceDataSource : DeviceEvents
    {
        /// <summary>
        /// 传感器数据。
        /// 必须用 ConcurrentDictionary：接收线程(OnDataReceived→SetDeviceData)与
        /// UI 刷新线程(RefreshDataTh→GetDeviceData)会并发读写此字典。普通 Dictionary
        /// 在并发读写下会发生 rehash 竞态，读取陷入无限循环（不抛异常、CPU 空转），
        /// 表现为读数面板定格在第一帧、心跳不再增长。
        /// </summary>
        public ConcurrentDictionary<string, object> DeviceData { get; } = new ConcurrentDictionary<string, object>();

        /// <summary>
        /// 设备的历史数据
        /// </summary>
        public Dictionary<string, List<string>> HistoryDeviceData { get; } = new Dictionary<string, List<string>>();


        #region 数据源操作

        /// <summary>
        /// 删除一个key
        /// </summary>
        public bool RemoveKey(string key)
        {
            object removed;
            return DeviceData.TryRemove(key, out removed);
        }

        /// <summary>
        /// 删除所有设备的key，上位机的保留key不会清除
        /// </summary>
        public bool ClearDeviceKey()
        {
            // 先取 key 快照再删除，避免并发修改集合
            foreach (var key in DeviceData.Keys.ToList())
            {
                //如果不是保留的key值那么都清除
                if (!InnerKeys.ADDR_KEY.Equals(key))
                {
                    object removed;
                    DeviceData.TryRemove(key, out removed);
                }
            }
            return true;
        }

        /// <summary>
        /// 获取设备数据
        /// </summary>
        /// <param name="key">需要的数据</param>
        /// <returns>数据的值,如果没有就返回null</returns>
        public string GetDeviceData(string key)
        {
            object o;
            if (DeviceData.TryGetValue(key, out o) && o != null)
            {
                return o.ToString();
            }
            return null;
        }

        /// <summary>
        /// 获取设备历史数据
        /// </summary>
        /// <param name="i">历史第几个数据</param>
        /// <param name="key">数据key</param>
        /// <returns>返回数据，如果没有数据就返回null</returns>
        public string GetHistoryDeviceData(int i, string key)
        {
            if (i < 0)
            {
                return null;
            }

            if (HistoryDeviceData.ContainsKey(key))
            {
                int position = HistoryDeviceData[key].Count - 1 - i;

                if (position >= 0)
                {
                    return HistoryDeviceData[key][position];
                }
                else
                {
                    return null;
                }
            }
            else
            {
                return null;
            }

        }

        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(string key, string value)
        {
            Put(key, value);
        }

        /// <summary>
        /// 设置设备地址
        /// </summary>
        /// <param name="addr"></param>
        public void SetAddr(string addr) {

            SetDeviceData(InnerKeys.ADDR_KEY, addr);
        }

        /// <summary>
        /// 获得地址
        /// </summary>
        /// <returns></returns>
        public string GetAddr()
        {
           return GetDeviceData(InnerKeys.ADDR_KEY);
        }

        #endregion
        
        /// <summary>
        /// 添加数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void Put(string key, object value)
        {
            // 当前数据
            DeviceData[key] = value;
            if (this is DeviceModel)
            {
                // Key刷新通知
                InvokeOnKeyUpdate((DeviceModel)this, key, value);
            }

            //// 保存到历史数据
            //if (HistoryDeviceData.ContainsKey(key))
            //{
            //    HistoryDeviceData[key].Add(value);
            //    if (HistoryDeviceData[key].Count > 200)
            //    {
            //        HistoryDeviceData[key].RemoveAt(0);
            //    }
            //}
            //else
            //{
            //    HistoryDeviceData[key] = new List<string>() { value };
            //}
        }

        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(ByteKey key, byte value) {
            Put(key.Key, value);
        }

        /// <summary>
        /// 获得数据
        /// </summary>
        /// <param name="dataKey"></param>
        /// <returns></returns>
        public byte? GetDeviceData(ByteKey dataKey) {
            string key = dataKey.Key;
            object o;
            if (DeviceData.TryGetValue(key, out o) && o is byte) {
                return (byte)o;
            }
            return null;
        }


        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(DoubleKey key, double value)
        {
            Put(key.Key, value);
        }

        /// <summary>
        /// 获得数据
        /// </summary>
        /// <param name="dataKey"></param>
        /// <returns></returns>
        public double? GetDeviceData(DoubleKey dataKey)
        {
            string key = dataKey.Key;
            object o;
            if (DeviceData.TryGetValue(key, out o) && o is double)
            {
                return (double)o;
            }
            return null;
        }


        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(FloatKey key, float value)
        {
            Put(key.Key, value);
        }

        /// <summary>
        /// 获得数据
        /// </summary>
        /// <param name="dataKey"></param>
        /// <returns></returns>
        public float? GetDeviceData(FloatKey dataKey)
        {
            string key = dataKey.Key;
            object o;
            if (DeviceData.TryGetValue(key, out o) && o is float)
            {
                return (float)o;
            }
            return null;
        }

        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(IntKey key, int value)
        {
            Put(key.Key, value);
        }

        /// <summary>
        /// 获得数据
        /// </summary>
        /// <param name="dataKey"></param>
        /// <returns></returns>
        public int? GetDeviceData(IntKey dataKey)
        {
            string key = dataKey.Key;
            object o;
            if (DeviceData.TryGetValue(key, out o) && o is int)
            {
                return (int)o;
            }
            return null;
        }


        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(ShortKey key, short value)
        {
            Put(key.Key, value);
        }

        /// <summary>
        /// 获得数据
        /// </summary>
        /// <param name="dataKey"></param>
        /// <returns></returns>
        public short? GetDeviceData(ShortKey dataKey)
        {
            string key = dataKey.Key;
            object o;
            if (DeviceData.TryGetValue(key, out o) && o is short)
            {
                return (short)o;
            }
            return null;
        }


        /// <summary>
        /// 设置数据
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void SetDeviceData(StringKey key, string value)
        {
            Put(key.Key, value);
        }

        /// <summary>
        /// 获得数据
        /// </summary>
        /// <param name="dataKey"></param>
        /// <returns></returns>
        public string? GetDeviceData(StringKey dataKey)
        {
            string key = dataKey.Key;
            object o;
            if (DeviceData.TryGetValue(key, out o) && o is string)
            {
                return (string)o;
            }
            return null;
        }
    }
}
