# Análisis de Brother iPrint&Scan (DCP-T520W) — ingeniería inversa con REA

Fecha: 2026-12-10 · Objetivo: entender la suite instalada y habilitar una app
de escaneo mejorada.

## 1. Qué es cada componente

| Componente | Identidad real (evidencia REA) |
|---|---|
| `IPSMONITOR\iPSMonitor.exe` | Solo un *apphost*. El código está en `iPSMonitor.dll` (226 tipos, .NET 10, namespaces `Rodem.Notifier.Wpf.*`). Es **solo el monitor de bandeja**: globos de notificación (ScanNotify, PrintFinish, DeviceStatus, Error, ApplicationUpdate, Offering), tray icon, `WorkflowAgentPipeServer`, `OfflineCheckerCtrl`. **No contiene motor de escaneo ni UI.** |
| `Brother iPrint&Scan.exe` | App principal: WPF **.NET Framework 4.8 x86**, MvvmCross + MahApps. Aquí vive la UI de escaneo. |
| `BRAppDevKitScan.dll` | SDK de escaneo gestionado (assembly .NET Fx 4.8, x86, MVID 0162a666…, 187 tipos / 920 métodos), namespace `Brooklyn.AppDevKit.Scan`. Tipos clave: `BasicScan` (`Scan`/`Cancel`/`GetCapabilities`/`CheckDocumentExist`), `ScanTicket`/`ScanTicketEx` (props: `Area`, `DocumentSize`, `ScanResolution`, `ColorType`, `ScanDuplex`, `PaperSource`, `ImageQualitySetting`, `AdvancedSetting`, `IsPushScan`…), `ScanArea` (X/Y/Width/Height + unidad), `EdgeCutParameter` (LeftMm/RightMm/TopMm/BottomMm, `IsReversedSignOfDevicePanel`), `ScanCoreApi`, `SDKDLLWrapper`, enums `E_AUTO_SCAN_SIZE`, `E_AUTO_DESKEW`, `E_AUTO_ROTATE`, `E_DOUBLE_FEED_DETECTION`, etc. |
| P/Invoke de `BRAppDevKitScan.dll` | → `ScanSDKLibraries\scndev01.dll` (`GetScanDevList`, `SetActiveScanDev`, `GetDeviceInformation`, `GetSupportedSettingsList`, `SetScanParameter`, `StartScan`, `GetScannedImage`, `GetScanResult`…) y → `ScanCoreApi` (motor nativo). También `BsAdditionalImageProcessing.dll` (`ExecuteDigitalImprinter`). |
| `ScanCoreApi.dll` (2.6 MB) | **Nativo x86** (sin CLI). Motor de imagen de Brother: aquí vive el procesamiento (auto-crop, deskew…). |
| `BsNetDevAccs/BsUsbDevAccs/BsStiDevAccs.dll` | **Nativos x86**: acceso de dispositivo por red/USB/STI. |
| Driver del escáner | `C:\Windows\System32\DriverStore\FileRepository\brimi19a.inf_amd64_*\`: `BsScanCoreApi.dll` (2.2 MB), `Bs*DevAccs.dll`, TWAIN (`TwDsFe.ds`, `TwDsUi.exe`, `TwTriplet.dll`), INIs por modelo (`DCP-T520WN.ini`/`DCP-T520WU.ini`). Driver instalado: `oem23.inf = brimi19a.inf` (clase Image, servicio `usbscan`), dispositivo `USB\VID_04F9&PID_0476&MI_01`. |

Conclusión clave: **todo el stack de escaneo de Brother está disponible como
componentes instalables** (gestionado + nativo), y además hay un driver WIA/TWAIN
estándar. Modificar `iPSMonitor.exe` no era el camino: es solo el notificador.

## 2. Diagnóstico de los problemas del usuario

- **"Escanea y no toma completo"**: el recorte automático de iPrint&Scan corre
  en el motor nativo (`E_AUTO_SCAN_SIZE` + `EdgeCutParameter` en
  `BRAppDevKitScan` → `ScanCoreApi`) *después* de capturar. Es agresivo y corta
  contenido. `ScanTicket.Area` permite área manual, pero la UI no lo expone.
- **Lentitud**: la app carga Azure IoT, WebView2, gRPC, offering/updates,
  notificaciones. Nada de eso es necesario para escanear.
- El driver WIA del DCP-T520W **no** expone propiedades de auto-recorte
  (tabla de propiedades verificada en runtime: 34 propiedades, ninguna con
  auto/crop/deskew). El recorte malo venía de la capa de la app, no del driver
  WIA.

## 3. Hallazgos del driver WIA Brother (brimi19a) en runtime

Volcado de la tabla de propiedades del ítem "Scan" (34 propiedades):

- **IDs no estándar**: `Horizontal Resolution` = id **6147** (estándar WIA:
  6146), `Vertical Resolution` = **6148**, `Current Intent` = **6146**.
  Posición/extensión sí son estándar (6149/6150/6151/6152). `Data Type`=4103,
  valores [0|2|3] (B&W/gris/color).
- **Resoluciones como lista**: [100|150|200|300|400|600|1200] (SubType=list,
  no range).
- **Formato preferido BMP** (`{B96B3CAB-…}`): aunque se pida el GUID de JPEG
  en la transferencia, el driver devuelve BMP. Hay que convertir.
- Cama completa: 1700×2338 device units a 200 dpi (8.5"×11.69").
- Sin propiedades de ADF (el T520W es solo flatbed) ni de auto-recorte.

## 4. Errores encontrados y soluciones (para el backend WIA)

1. **"COM object separated from its underlying RCW"**: los objetos WIA se
   creaban en un hilo STA desechable. Solución: un **hilo STA persistente con
   Dispatcher** (`ScanEngine`) y canalizar todas las llamadas COM por él.
2. **"El parámetro no es correcto"** al setear 6146=100: 6146 es *Current
   Intent* en este driver, no XRES. Solución: resolver propiedades **por
   nombre** y snap a los valores de lista soportados.
3. Transferencia: probar JPEG → PNG → BMP; si llega BMP, convertir a JPEG.

## 5. Evidencias REA (IDs)

- `ev_c687fc03…` — inspect_managed_artifact BRAppDevKitScan.dll (PE/CLI, .NET Fx 4.8)
- `ev_ef6013d4…` — inspect_managed_members BRAppDevKitScan.dll (tipos/miembros)
- `ev_c0e8f743…` — inspect_managed_artifact IPSMONITOR\iPSMonitor.dll (.NET 10, 226 tipos)
- Límites nativos de BRAppDevKitScan.dll (ModuleRef scndev01.dll / ScanCoreApi)
- Driverstore brimi19a + registro PnP (oem23.inf, usbscan, VID_04F9&PID_0476)

## 6. Decisiones

- **Backend elegido: WIA estándar** (híbrido: arquitectura abierta para
  enchufar el SDK de Brother después). Conexión USB. UI estilo escáner moderno.
- El SDK de Brother quedaría para: escaneo por botón del panel (push scan),
  impresora/imprinter digital, y demás funciones propietarias. Requiere
  x86 + .NET Fx 4.8.
