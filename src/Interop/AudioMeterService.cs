using System;
using System.Runtime.InteropServices;

namespace YtmLyrics.Interop
{
    public struct AudioMeterSample
    {
        public float Left;
        public float Right;
        public float Peak;
        public float Beat;
        public float Energy;
    }

    public class AudioMeterService : IDisposable
    {
        private const int EDataFlowRender = 0;
        private const int ERoleMultimedia = 1;
        private const int CLSCTX_ALL = 23;

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int NotImpl1();
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig]
            int GetPeakValue(out float pfPeak);
            [PreserveSig]
            int GetMeteringChannelCount(out uint pnChannelCount);
            [PreserveSig]
            int GetChannelsPeakValues(uint u32ChannelCount, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] afPeakValues);
            [PreserveSig]
            int QueryHardwareSupport(out uint pdwHardwareSupportMask);
        }

        private IAudioMeterInformation _meter;
        private uint _channelCount = 2;
        private float[] _channels = new float[2];
        private DateTime _lastInitAttempt = DateTime.MinValue;

        // Adaptive AGC + beat transient state
        private float _runningAvg = 0.08f;
        private float _runningMax = 0.25f;
        private float _smoothEnergy = 0f;
        private float _smoothBeat = 0f;
        private float _smoothLeft = 0f;
        private float _smoothRight = 0f;

        private bool EnsureMeter()
        {
            if (_meter != null) return true;
            if ((DateTime.UtcNow - _lastInitAttempt).TotalSeconds < 2.0) return false;
            _lastInitAttempt = DateTime.UtcNow;

            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                int hr = enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out device);
                if (hr != 0 || device == null) return false;

                Guid iid = typeof(IAudioMeterInformation).GUID;
                object obj;
                hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out obj);
                if (hr != 0 || obj == null) return false;

                _meter = (IAudioMeterInformation)obj;
                uint ch = 2;
                if (_meter.GetMeteringChannelCount(out ch) == 0 && ch > 0 && ch <= 8)
                {
                    _channelCount = ch;
                    _channels = new float[ch];
                }
                return true;
            }
            catch
            {
                ReleaseMeter();
                return false;
            }
            finally
            {
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private void ReleaseMeter()
        {
            if (_meter != null)
            {
                try { Marshal.ReleaseComObject(_meter); } catch { }
                _meter = null;
            }
        }

        public AudioMeterSample Sample()
        {
            AudioMeterSample res = new AudioMeterSample();
            if (!EnsureMeter()) return res;

            try
            {
                float peak = 0f;
                int hr = _meter.GetPeakValue(out peak);
                if (hr != 0)
                {
                    ReleaseMeter();
                    return res;
                }

                float left = peak;
                float right = peak;
                if (_channelCount >= 2)
                {
                    if (_meter.GetChannelsPeakValues(_channelCount, _channels) == 0)
                    {
                        left = _channels[0];
                        right = _channels[1];
                    }
                }

                // Adaptive gain control so quiet & loud songs both produce rich reactive lighting
                if (peak > 0.0005f)
                {
                    _runningMax = Math.Max(peak, _runningMax * 0.992f);
                    _runningMax = Math.Max(0.015f, _runningMax);
                    _runningAvg = _runningAvg * 0.93f + peak * 0.07f;
                }
                else
                {
                    _runningMax = Math.Max(0.015f, _runningMax * 0.985f);
                    _runningAvg *= 0.90f;
                }

                float normPeak = Clamp01(peak / _runningMax);
                float normLeft = Clamp01(left / _runningMax);
                float normRight = Clamp01(right / _runningMax);

                // Beat spike = positive delta above rolling average
                float transient = (peak - _runningAvg * 1.04f) / Math.Max(0.008f, _runningMax * 0.45f);
                float rawBeat = Clamp01(transient);

                // Fast attack, smooth decay
                _smoothEnergy = normPeak > _smoothEnergy
                    ? _smoothEnergy * 0.35f + normPeak * 0.65f
                    : _smoothEnergy * 0.82f + normPeak * 0.18f;

                _smoothLeft = normLeft > _smoothLeft
                    ? _smoothLeft * 0.35f + normLeft * 0.65f
                    : _smoothLeft * 0.82f + normLeft * 0.18f;

                _smoothRight = normRight > _smoothRight
                    ? _smoothRight * 0.35f + normRight * 0.65f
                    : _smoothRight * 0.82f + normRight * 0.18f;

                _smoothBeat = rawBeat > _smoothBeat
                    ? _smoothBeat * 0.2f + rawBeat * 0.8f
                    : _smoothBeat * 0.72f;

                res.Peak = normPeak;
                res.Left = _smoothLeft;
                res.Right = _smoothRight;
                res.Energy = _smoothEnergy;
                res.Beat = _smoothBeat;
                return res;
            }
            catch
            {
                ReleaseMeter();
                return res;
            }
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        public void Dispose()
        {
            ReleaseMeter();
        }
    }
}
