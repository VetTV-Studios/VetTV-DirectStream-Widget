using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace StreamerHost
{
    /// <summary>
    /// Lists DirectShow audio inputs by the names FFmpeg's dshow input accepts.
    /// "ffmpeg -list_devices" also opens every camera, which makes Windows show a
    /// camera permission prompt on first use and blocks until the user answers.
    /// This reads only the audio category, so no camera is touched.
    /// </summary>
    public static class AudioInputs
    {
        private static readonly Guid SystemDeviceEnum = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
        private static readonly Guid AudioInputCategory = new("33D9A762-90C8-11D0-BD43-00A0C911CE86");

        public static List<string> List()
        {
            var names = new List<string>();
            var devices = (ICreateDevEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(SystemDeviceEnum, true));
            Guid category = AudioInputCategory;
            Marshal.ThrowExceptionForHR(devices.CreateClassEnumerator(ref category, out IEnumMoniker monikers, 0));
            if (monikers == null)
            {
                return names; // S_FALSE: the category is empty.
            }

            var moniker = new IMoniker[1];
            while (monikers.Next(1, moniker, IntPtr.Zero) == 0)
            {
                try
                {
                    Guid bagId = typeof(IPropertyBag).GUID;
                    moniker[0].BindToStorage(null, null, ref bagId, out object bag);
                    object name = null;
                    if (((IPropertyBag)bag).Read("FriendlyName", ref name, IntPtr.Zero) == 0 &&
                        name is string text && text.Length > 0)
                    {
                        names.Add(text);
                    }
                }
                catch (COMException)
                {
                    // One broken driver must not hide the other devices.
                }
            }
            return names;
        }

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig]
            int CreateClassEnumerator(ref Guid category, out IEnumMoniker monikers, int flags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig]
            int Read([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object value, IntPtr errorLog);

            [PreserveSig]
            int Write([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object value);
        }
    }
}
