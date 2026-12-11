using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Prueba aislada de la transferencia POR BANDAS de WIA (datos progresivos).
/// TestBanded.exe [dpi]
/// Usa la API COM cruda de WIA 1.0 (IWiaDevMgr → IWiaItem → IWiaDataTransfer
/// ::idtGetBandedData), que entrega los datos en bandas MIENTRAS el carro
/// escanea. Registra cuándo llega cada banda para verificar que el flujo es
/// progresivo y no de golpe al final.
/// </summary>
internal static class TestBanded
{
    // ---- CLSID / IID (wia_xp.h + registro) ----
    static readonly Guid CLSID_WiaDevMgr = new Guid("A1F4E726-8CF1-11D1-BF92-0060081ED811");
    static readonly Guid IID_IWiaDevMgr = new Guid("5EB2502A-8CF1-11D1-BF92-0060081ED811");
    static readonly Guid IID_IWiaDataTransfer = new Guid("A6CEF998-A5B0-11D2-A08F-00C04F72DC3C");

    // ---- IWiaDevMgr (WIA 1.0, vtable de wia_xp.h) ----
    [ComImport, Guid("5EB2502A-8CF1-11D1-BF92-0060081ED811"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWiaDevMgr
    {
        [PreserveSig] int EnumDeviceInfo(int lFlag, out IEnumWiaDevInfo ppIEnum);
        [PreserveSig] int CreateDevice([MarshalAs(UnmanagedType.BStr)] string bstrDeviceID, out IWiaItem ppWiaItemRoot);
        [PreserveSig] int SelectDeviceDlg(IntPtr hwndParent, int lDeviceType, int lFlags,
            [MarshalAs(UnmanagedType.BStr)] ref string pbstrDeviceID, out IWiaItem ppItemRoot);
        [PreserveSig] int SelectDeviceDlgID(IntPtr hwndParent, int lDeviceType, int lFlags,
            [MarshalAs(UnmanagedType.BStr)] ref string pbstrDeviceID);
        [PreserveSig] int GetImageDlg(IntPtr hwndParent, int lDeviceType, int lFlags, int lIntent,
            IWiaItem pItemRoot, [MarshalAs(UnmanagedType.BStr)] string bstrFilename, ref Guid pguidFormat);
        [PreserveSig] int RegisterEventCallbackProgram(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrDeviceID,
            ref Guid pEventGUID, [MarshalAs(UnmanagedType.BStr)] string bstrFullAppName,
            [MarshalAs(UnmanagedType.BStr)] string bstrCommandLineArg,
            [MarshalAs(UnmanagedType.BStr)] string bstrName, [MarshalAs(UnmanagedType.BStr)] string bstrDescription);
        [PreserveSig] int RegisterEventCallbackInterface(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrDeviceID,
            ref Guid pEventGUID, IntPtr pIWiaEventCallback, IntPtr pEventObject);
        [PreserveSig] int RegisterEventCallbackCLSID(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrDeviceID,
            ref Guid pEventGUID, ref Guid pClsID, [MarshalAs(UnmanagedType.BStr)] string bstrName,
            [MarshalAs(UnmanagedType.BStr)] string bstrDescription, [MarshalAs(UnmanagedType.BStr)] string bstrIcon);
        [PreserveSig] int AddDeviceDlg(IntPtr hwndParent, int lFlags);
    }

    [ComImport, Guid("5E38B83C-8CF1-11D1-BF92-0060081ED811")] // IID_IEnumWIA_DEV_INFO
    interface IEnumWiaDevInfo
    {
        [PreserveSig] int Next(uint celt, out IWiaPropertyStorage rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumWiaDevInfo ppIEnum);
        [PreserveSig] int GetCount(out uint pcelt);
    }

    // ---- IWiaPropertyStorage (IPropertyStorage + extras de WIA) ----
    [ComImport, Guid("98B5E8A0-29CC-491A-AAC0-E6DB4FDCCEB6"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWiaPropertyStorage
    {
        [PreserveSig] int ReadMultiple(uint cpspec,
            [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec,
            [In, Out, MarshalAs(UnmanagedType.LPArray)] PROPVARIANT[] rgpropvar);
        [PreserveSig] int WriteMultiple(uint cpspec,
            [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec,
            [In, MarshalAs(UnmanagedType.LPArray)] PROPVARIANT[] rgpropvar, int propidNameFirst);
        [PreserveSig] int DeleteMultiple(uint cpspec, [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec);
        [PreserveSig] int ReadPropertyNames(uint cpropid, [In, MarshalAs(UnmanagedType.LPArray)] int[] rgpropid, IntPtr[] rglpwstrName);
        [PreserveSig] int WritePropertyNames(uint cpropid, [In, MarshalAs(UnmanagedType.LPArray)] int[] rgpropid, IntPtr[] rglpwstrName);
        [PreserveSig] int DeletePropertyNames(uint cpropid, [In, MarshalAs(UnmanagedType.LPArray)] int[] rgpropid);
        [PreserveSig] int Commit(int grfCommitFlags);
        [PreserveSig] int Revert();
        [PreserveSig] int Enum(out IntPtr ppenum);
        [PreserveSig] int SetTimes(IntPtr pctime, IntPtr patime, IntPtr pmtime);
        [PreserveSig] int SetClass(ref Guid clsid);
        [PreserveSig] int Stat(IntPtr pstatpsstg);
        [PreserveSig] int GetPropertyAttributes(uint cpspec,
            [In, MarshalAs(UnmanagedType.LPArray)] PROPSPEC[] rgpspec, [In, Out, MarshalAs(UnmanagedType.LPArray)] uint[] rgflags,
            [In, Out, MarshalAs(UnmanagedType.LPArray)] PROPVARIANT[] rgpropvar);
        [PreserveSig] int GetCount(out uint pulNumProps);
        [PreserveSig] int GetPropertyStream(ref Guid pCompatibilityId, out IntPtr ppIStream);
        [PreserveSig] int SetPropertyStream(ref Guid pCompatibilityId, IntPtr pIStream);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROPSPEC
    {
        public uint ulKind;   // 0 = LPWSTR, 1 = PROPID
        public IntPtr lpwstr; // unión: puntero o propid
        public static PROPSPEC PorNombre(string nombre)
        {
            return new PROPSPEC { ulKind = 0, lpwstr = Marshal.StringToCoTaskMemUni(nombre) };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROPVARIANT
    {
        public short vt;
        public short r1, r2, r3;
        public IntPtr p;  // unión (en x64 alineada a 8)
        public IntPtr p2; // relleno: PROPVARIANT nativo mide 24 bytes en x64
        public static PROPVARIANT Clsid(Guid g)
        {
            IntPtr mem = Marshal.AllocCoTaskMem(16);
            Marshal.StructureToPtr(g, mem, false);
            return new PROPVARIANT { vt = 72 /* VT_CLSID */, p = mem };
        }
        public static PROPVARIANT I4(int v)
        {
            return new PROPVARIANT { vt = 3 /* VT_I4 */, p = (IntPtr)v };
        }
        public static PROPVARIANT Bstr(string s)
        {
            return new PROPVARIANT { vt = 8 /* VT_BSTR */, p = Marshal.StringToBSTR(s) };
        }
        public int AsI4() { return (int)p.ToInt64(); }
        public string AsBstr() { return Marshal.PtrToStringUni(p); }
        public Guid AsClsid() { return Marshal.PtrToStructure<Guid>(p); }
        public void Limpiar() { PropVariantClear(ref this); }
    }

    // ---- IWiaItem (WIA 1.0, vtable de wia_xp.h, 15 métodos) ----
    [ComImport, Guid("4DB1AD10-3391-11D2-9A33-00C04FA36145"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWiaItem
    {
        [PreserveSig] int GetItemType(out int pItemType);
        [PreserveSig] int AnalyzeItem(int lFlags);
        [PreserveSig] int EnumChildItems(out IEnumWiaItem ppIEnumWiaItem);
        [PreserveSig] int DeleteItem(int lFlags);
        [PreserveSig] int CreateChildItem(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrItemName,
            [MarshalAs(UnmanagedType.BStr)] string bstrFullItemName, out IWiaItem ppIWiaItem);
        [PreserveSig] int EnumRegisterEventInfo(int lFlags, ref Guid pEventGUID, out IntPtr ppIEnum);
        [PreserveSig] int FindItemByName(int lFlags, [MarshalAs(UnmanagedType.BStr)] string bstrFullItemName, out IWiaItem ppIWiaItem);
        [PreserveSig] int DeviceDlg(IntPtr hwndParent, int lFlags, int lIntent, out int plItemCount, IntPtr ppIWiaItem);
        [PreserveSig] int DeviceCommand(int lFlags, ref Guid pCmdGUID, out IWiaItem ppIWiaItem);
        [PreserveSig] int GetRootItem(out IWiaItem ppIWiaItem);
        [PreserveSig] int EnumDeviceCapabilities(int lFlags, out IntPtr ppIEnumWIA_DEV_CAPS);
        [PreserveSig] int DumpItemData([MarshalAs(UnmanagedType.BStr)] out string bstrData);
        [PreserveSig] int DumpDrvItemData([MarshalAs(UnmanagedType.BStr)] out string bstrData);
        [PreserveSig] int DumpTreeItemData([MarshalAs(UnmanagedType.BStr)] out string bstrData);
        [PreserveSig] int Diagnostic(IntPtr pBuffer);
    }

    [ComImport, Guid("5E8383FC-3391-11D2-9A33-00C04FA36145"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumWiaItem
    {
        [PreserveSig] int Next(uint celt, out IWiaItem rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumWiaItem ppIEnum);
    }

    // ---- IWiaDataTransfer + callback (transferencia por bandas) ----
    [ComImport, Guid("A6CEF998-A5B0-11D2-A08F-00C04F72DC3C"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWiaDataTransfer
    {
        [PreserveSig] int idtGetData(IntPtr pMedium, IntPtr pCallback); // no se usa
        [PreserveSig] int idtGetBandedData(ref WIA_DATA_TRANSFER_INFO info, IWiaDataCallback callback);
        [PreserveSig] int idtQueryGetData(ref WIA_FORMAT_INFO pfe);
        [PreserveSig] int idtEnumWIA_FORMAT_INFO(out IntPtr ppEnum);
        [PreserveSig] int idtGetExtendedTransferInfo(ref WIA_EXTENDED_TRANSFER_INFO info);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WIA_DATA_TRANSFER_INFO
    {
        public uint ulSize;
        public uint ulSection;
        public uint ulBufferSize;
        public int bDoubleBuffer;
        public uint r1, r2, r3;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WIA_FORMAT_INFO
    {
        public Guid guid;
        public int tymed;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WIA_EXTENDED_TRANSFER_INFO
    {
        public uint ulSize, ulMinBufferSize, ulOptimalBufferSize, ulMaxBufferSize, ulNumBuffers;
    }

    [ComImport, Guid("A558A866-A5B0-11D2-A08F-00C04F72DC3C"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWiaDataCallback
    {
        [PreserveSig] int BandedDataCallback(int lMessage, int lStatus, int lPercentComplete,
            int lOffset, int lLength, int lReserved, int lResLength, IntPtr pbBuffer);
    }

    [ComVisible(true)]
    class MiCallback : IWiaDataCallback
    {
        public Func<int, int, int, int, int, IntPtr, int> Handler;
        public int BandedDataCallback(int lMessage, int lStatus, int lPercentComplete,
            int lOffset, int lLength, int lReserved, int lResLength, IntPtr pbBuffer)
            => Handler != null ? Handler(lMessage, lStatus, lPercentComplete, lOffset, lLength, pbBuffer) : 0;
    }

    // ---- IEnumSTATPROPSTG (enumerar nombres de propiedades) ----
    [ComImport, Guid("00000139-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumSTATPROPSTG
    {
        [PreserveSig] int Next(uint celt, IntPtr rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumSTATPROPSTG ppenum);
    }

    // ---- IEnumWIA_FORMAT_INFO ----
    [ComImport, Guid("81BEFC5B-656D-44F1-B24C-D41D51B4DC81"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumWIA_FORMAT_INFO
    {
        [PreserveSig] int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray)] WIA_FORMAT_INFO[] rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumWIA_FORMAT_INFO ppIEnum);
        [PreserveSig] int GetCount(out uint pcelt);
    }

    // ---- helpers de propiedades ----
    static int LeerI4(IWiaPropertyStorage ps, string nombre, int defecto)
    {
        var spec = new[] { PROPSPEC.PorNombre(nombre) };
        var val = new PROPVARIANT[1];
        if (ps.ReadMultiple(1, spec, val) >= 0 && val[0].vt == 3) return val[0].AsI4();
        return defecto;
    }

    static string LeerStr(IWiaPropertyStorage ps, string nombre)
    {
        var spec = new[] { PROPSPEC.PorNombre(nombre) };
        var val = new PROPVARIANT[1];
        if (ps.ReadMultiple(1, spec, val) >= 0 && val[0].vt == 8) return val[0].AsBstr() ?? "";
        return "";
    }

    static void VolcarPropiedades(IWiaPropertyStorage ps)
    {
        IntPtr pEnum;
        if (ps.Enum(out pEnum) < 0) { Console.WriteLine("(no se pudo enumerar)"); return; }
        var en = (IEnumSTATPROPSTG)Marshal.GetObjectForIUnknown(pEnum);
        var buf = Marshal.AllocCoTaskMem(16);
        for (;;)
        {
            uint leidos;
            en.Next(1, buf, out leidos);
            if (leidos == 0) break;
            IntPtr nombre = Marshal.ReadIntPtr(buf);
            int propid = Marshal.ReadInt32(buf, 8);
            short vt = Marshal.ReadInt16(buf, 12);
            string n = nombre != IntPtr.Zero ? Marshal.PtrToStringUni(nombre) : "?";
            Console.WriteLine("    [{0}] \"{1}\" vt={2}", propid, n, vt);
            if (nombre != IntPtr.Zero) Marshal.FreeCoTaskMem(nombre);
        }
        Marshal.FreeCoTaskMem(buf);
    }

    static int Escribir(IWiaPropertyStorage ps, string nombre, PROPVARIANT valor)
    {
        var spec = new[] { PROPSPEC.PorNombre(nombre) };
        int hr = ps.WriteMultiple(1, spec, new[] { valor }, 0);
        valor.Limpiar();
        return hr;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        int dpi = args.Length > 0 ? int.Parse(args[0]) : 100;
        var sw = Stopwatch.StartNew();

        // 1) DeviceID vía capa Automation (probada y estable).
        dynamic dmAuto = Activator.CreateInstance(Type.GetTypeFromProgID("WIA.DeviceManager"));
        string deviceId = null;
        foreach (dynamic info in dmAuto.DeviceInfos)
        {
            if ((int)info.Type == 1) { deviceId = (string)info.DeviceID; break; } // 1 = escáner
        }
        if (deviceId == null) { Console.WriteLine("SIN ESCÁNER"); return 2; }
        Console.WriteLine("DeviceID: {0}", deviceId);
        Console.WriteLine("Conectando en {0:0.0}s…", sw.Elapsed.TotalSeconds);

        // 2) Device manager crudo + crear el dispositivo y buscar el ítem hoja (flatbed).
        Guid iidDevMgr = IID_IWiaDevMgr, clsidDevMgr = CLSID_WiaDevMgr;
        IntPtr pDevMgr;
        int hr = CoCreateInstance(ref clsidDevMgr, IntPtr.Zero, 4 /* CLSCTX_LOCAL_SERVER */, ref iidDevMgr, out pDevMgr);
        if (hr < 0) { Console.WriteLine("CoCreateInstance WiaDevMgr hr=0x{0:X8}", hr & 0xFFFFFFFF); return 1; }
        var dm = (IWiaDevMgr)Marshal.GetObjectForIUnknown(pDevMgr);

        IWiaItem raiz;
        hr = dm.CreateDevice(deviceId, out raiz);
        if (hr < 0) { Console.WriteLine("CreateDevice hr=0x{0:X8}", hr & 0xFFFFFFFF); return 3; }
        Console.WriteLine("Dispositivo creado en {0:0.0}s", sw.Elapsed.TotalSeconds);

        int tipoRaiz;
        raiz.GetItemType(out tipoRaiz);
        Console.WriteLine("Raíz: tipo={0}", tipoRaiz);
        VolcarPropiedades((IWiaPropertyStorage)raiz);

        IWiaItem item = raiz;
        IEnumWiaItem hijos;
        if (raiz.EnumChildItems(out hijos) >= 0)
        {
            for (;;)
            {
                IWiaItem h; uint leidos;
                if (hijos.Next(1, out h, out leidos) < 0 || leidos == 0) break;
                int tipo; h.GetItemType(out tipo);
                var ps = (IWiaPropertyStorage)h;
                string nombre = LeerStr(ps, "Item Name");
                Console.WriteLine("  hijo: \"{0}\" tipo={1}", nombre, tipo);
                // 1 = imagen, 2 = archivo: ítem de datos transferible
                if (item == raiz && (tipo & 3) != 0 && (nombre.IndexOf("Feeder", StringComparison.OrdinalIgnoreCase) < 0))
                    item = h;
            }
        }
        if (item == raiz) Console.WriteLine("AVISO: sin hijo transferible, probando con la raíz");

        var psi = (IWiaPropertyStorage)item;
        Console.WriteLine("Ítem elegido: \"{0}\", res actual {1}x{2}",
            LeerStr(psi, "Item Name"),
            LeerI4(psi, "Horizontal Resolution", 0), LeerI4(psi, "Vertical Resolution", 0));
        VolcarPropiedades(psi);

        bool sinConfig = args.Length > 1 && args[1] == "raw"; // bisect: transferir sin tocar propiedades

        // Valores ANTES de tocar nada (los extents están en píxeles de la res actual).
        int oldXRes = LeerI4(psi, "Horizontal Resolution", dpi);
        int oldYRes = LeerI4(psi, "Vertical Resolution", dpi);
        int oldXExt = LeerI4(psi, "Horizontal Extent", 0);
        int oldYExt = LeerI4(psi, "Vertical Extent", 0);
        Console.WriteLine("Antes: res {0}x{1}, extents {2}x{3}", oldXRes, oldYRes, oldXExt, oldYExt);

        // 4) QI a IWiaDataTransfer (antes de configurar, para las sondas).
        var transfer = item as IWiaDataTransfer;
        if (transfer == null) { Console.WriteLine("QI IWiaDataTransfer FALLÓ"); return 4; }
        Console.WriteLine("QI IWiaDataTransfer OK");

        // 3) Configurar por NOMBRE.
        if (!sinConfig)
        {
        Console.WriteLine("XRes → {0}: hr=0x{1:X8}", dpi, Escribir(psi, "Horizontal Resolution", PROPVARIANT.I4(dpi)) & 0xFFFFFFFF);
        Console.WriteLine("YRes → {0}: hr=0x{1:X8}", dpi, Escribir(psi, "Vertical Resolution", PROPVARIANT.I4(dpi)) & 0xFFFFFFFF);
        Console.WriteLine("DataType → 3: hr=0x{0:X8}", Escribir(psi, "Data Type", PROPVARIANT.I4(3)) & 0xFFFFFFFF);
        try
        {
            int hrFmt = Escribir(psi, "Format", PROPVARIANT.Clsid(new Guid("{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}"))); // BMP
            Console.WriteLine("Format → BMP: hr=0x{0:X8}", hrFmt & 0xFFFFFFFF);
        }
        catch (Exception ex) { Console.WriteLine("Format → BMP: EXCEPCIÓN " + ex.Message); }

        // TYMED_CALLBACK (128, constante WIA): requerido por idtGetBandedData.
        // En WIA la propiedad se llama "Media Type" (WIA_IPA_TYMED, 4108).
        Console.WriteLine("MediaType → 128 (callback): hr=0x{0:X8}", Escribir(psi, "Media Type", PROPVARIANT.I4(128)) & 0xFFFFFFFF);

        // ¿El driver honra "Buffer Size" para su buffering interno? Si sí,
        // buffers chicos fuerzan el flush progresivo durante el barrido.
        int bufDeseado = args.Length > 2 ? int.Parse(args[2]) : 0;
        if (bufDeseado > 0)
        {
            Console.WriteLine("BufferSize → {0}: hr=0x{1:X8}", bufDeseado, Escribir(psi, "Buffer Size", PROPVARIANT.I4(bufDeseado)) & 0xFFFFFFFF);
            Console.WriteLine("BufferSize leído: {0}", LeerI4(psi, "Buffer Size", -1));
        }
        var wfi = new WIA_FORMAT_INFO { guid = new Guid("{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}"), tymed = 64 /* TYMED_CALLBACK */ };
        Console.WriteLine("QueryGetData(BMP, callback): hr=0x{0:X8}", transfer.idtQueryGetData(ref wfi) & 0xFFFFFFFF);
        var wfi2 = new WIA_FORMAT_INFO { guid = new Guid("{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}"), tymed = 1 /* TYMED_FILE */ };
        Console.WriteLine("QueryGetData(BMP, archivo): hr=0x{0:X8}", transfer.idtQueryGetData(ref wfi2) & 0xFFFFFFFF);

        // ¿Qué formatos/tymed soporta realmente el driver?
        IntPtr pEnumFmt;
        int hrEnum = transfer.idtEnumWIA_FORMAT_INFO(out pEnumFmt);
        if (hrEnum >= 0 && pEnumFmt != IntPtr.Zero)
        {
            var enFmt = (IEnumWIA_FORMAT_INFO)Marshal.GetObjectForIUnknown(pEnumFmt);
            var fi = new WIA_FORMAT_INFO[1];
            for (;;)
            {
                uint leidos;
                if (enFmt.Next(1, fi, out leidos) < 0 || leidos == 0) break;
                Console.WriteLine("  soporta: {0} tymed={1}", fi[0].guid, fi[0].tymed);
            }
        }
        else Console.WriteLine("idtEnumWIA_FORMAT_INFO hr=0x{0:X8}", hrEnum & 0xFFFFFFFF);

        // ¿Qué formato quedó activo?
        var specF = new[] { PROPSPEC.PorNombre("Format") };
        var valF = new PROPVARIANT[1];
        if (psi.ReadMultiple(1, specF, valF) >= 0)
        {
            if (valF[0].vt == 72 /* VT_CLSID */) Console.WriteLine("Format actual: {0}", valF[0].AsClsid());
            else if (valF[0].vt == 8) Console.WriteLine("Format actual (BSTR): {0}", valF[0].AsBstr());
            else Console.WriteLine("Format actual: vt={0}", valF[0].vt);
        }

        // Renegociar extents para la NUEVA resolución (escala desde la res vieja):
        // igual que la app — si quedan en unidades de la res vieja, el driver
        // rechaza la transferencia (E_INVALIDARG).
        int extentX = oldXExt > 0 ? (int)((long)oldXExt * dpi / Math.Max(1, oldXRes)) : 0;
        int extentY = oldYExt > 0 ? (int)((long)oldYExt * dpi / Math.Max(1, oldYRes)) : 0;
        Console.WriteLine("Extents {0}×{1} a {2} dpi", extentX, extentY, dpi);
        int hrX = Escribir(psi, "Horizontal Extent", PROPVARIANT.I4(extentX));
        int hrY = Escribir(psi, "Vertical Extent", PROPVARIANT.I4(extentY));
        Console.WriteLine("XExtent → {0}: hr=0x{1:X8}", extentX, hrX & 0xFFFFFFFF);
        Console.WriteLine("YExtent → {0}: hr=0x{1:X8}", extentY, hrY & 0xFFFFFFFF);
        Console.WriteLine("XPos → 0: hr=0x{0:X8}", Escribir(psi, "Horizontal Pos", PROPVARIANT.I4(0)) & 0xFFFFFFFF);
        Console.WriteLine("YPos → 0: hr=0x{0:X8}", Escribir(psi, "Vertical Pos", PROPVARIANT.I4(0)) & 0xFFFFFFFF);
        } // if (!sinConfig)

        var ext = new WIA_EXTENDED_TRANSFER_INFO { ulSize = (uint)Marshal.SizeOf(typeof(WIA_EXTENDED_TRANSFER_INFO)) };
        transfer.idtGetExtendedTransferInfo(ref ext);
        Console.WriteLine("Transfer info: óptimo={0}, mínimo={1}, máx={2}, buffers={3}",
            ext.ulOptimalBufferSize, ext.ulMinBufferSize, ext.ulMaxBufferSize, ext.ulNumBuffers);

        var ms = new MemoryStream();
        int bandas = 0;
        double tPrimerDato = -1, tMitad = -1, t25 = -1, t75 = -1;
        long total = 0;
        bool cabeceraLogueada = false;
        Guid iidDt = IID_IWiaDataTransfer;

        var cb = new MiCallback
        {
            Handler = (mensaje, estado, porcentaje, offset, largo, buffer) =>
            {
                if (mensaje == 1) // IT_MSG_DATA_HEADER
                {
                    byte[] tmp = new byte[24];
                    if (buffer != IntPtr.Zero && largo >= 24) Marshal.Copy(buffer, tmp, 0, 24);
                    Console.WriteLine("HEADER: msg buf {0} bytes", largo);
                    return 0;
                }
                if (mensaje == 2 && largo > 0 && buffer != IntPtr.Zero) // IT_MSG_DATA
                {
                    byte[] tmp = new byte[largo];
                    Marshal.Copy(buffer, tmp, 0, largo);
                    ms.Write(tmp, 0, largo);
                    total += largo;
                    bandas++;
                    if (tPrimerDato < 0) tPrimerDato = sw.Elapsed.TotalSeconds;
                    if (t25 < 0 && bandas > 13) t25 = sw.Elapsed.TotalSeconds;
                    if (tMitad < 0 && bandas > 26) tMitad = sw.Elapsed.TotalSeconds;
                    if (t75 < 0 && bandas > 39) t75 = sw.Elapsed.TotalSeconds;
                    if (!cabeceraLogueada && ms.Length >= 34 && ms.GetBuffer()[0] == (byte)'B')
                    {
                        var b = ms.GetBuffer();
                        int ancho = BitConverter.ToInt32(b, 18);
                        int alto = BitConverter.ToInt32(b, 22);
                        ushort bpp = BitConverter.ToUInt16(b, 28);
                        Console.WriteLine("BMP: {0}×{1} {2}bpp", ancho, alto, bpp);
                        cabeceraLogueada = true;
                    }
                }
                return 0; // S_OK = continuar
            }
        };

        var info2 = new WIA_DATA_TRANSFER_INFO
        {
            ulSize = (uint)Marshal.SizeOf(typeof(WIA_DATA_TRANSFER_INFO)),
            ulBufferSize = 1024 * 1024 // 1 MB por banda
        };
        if (ext.ulOptimalBufferSize > 0) info2.ulBufferSize = ext.ulOptimalBufferSize;
        hr = transfer.idtGetBandedData(ref info2, cb);
        Console.WriteLine("idtGetBandedData hr=0x{0:X8}", hr & 0xFFFFFFFF);
        if (hr < 0) return 5;

        Console.WriteLine("Bandas={0}, total={1} bytes, fin={2:0.0}s", bandas, total, sw.Elapsed.TotalSeconds);
        Console.WriteLine("PRIMER dato a {0:0.00}s | 25% a {1:0.00}s | 50% a {2:0.00}s | 75% a {3:0.00}s | fin a {4:0.00}s",
            tPrimerDato, t25, tMitad, t75, sw.Elapsed.TotalSeconds);

        string salida = Path.Combine(Path.GetTempPath(), "banded.bmp");
        File.WriteAllBytes(salida, ms.ToArray());
        Console.WriteLine("Guardado: " + salida);
        return 0;
    }

    [DllImport("ole32.dll", PreserveSig = false)]
    static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT pvar);
}
