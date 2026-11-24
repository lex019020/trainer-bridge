# Поддержка macOS — что завязано на Windows

*English summary: what is Windows-only in Trainer Bridge today and what a macOS port needs (CoreBluetooth
without MAC addresses, built-in dns-sd, menu-bar app and overlay window, ScreenCaptureKit + CGEvent for junction
clicks, permissions, tests without System.Drawing).*

Сейчас мост работает только на Windows. Заметка для того, кто будет делать версию для Mac: что уже переносимо,
что придётся писать заново и на какие грабли уже наступили на Windows.

## Как устроено сейчас

Всё платформенно-независимое — в `src/TrainerBridge.Core` (`net10.0`), включая сам движок. Операционная система
нужна ему только через интерфейсы из [`Platform/IPlatform.cs`](../src/TrainerBridge.Core/Platform/IPlatform.cs):

| Интерфейс | Что делает | Windows-реализация |
|---|---|---|
| `IPlatform` | создаёт устройства и mDNS, отдаёт экран, мышь, клавиатуру | `src/TrainerBridge/Platform/WindowsPlatform.cs` |
| `ITrainerDevice` | станок FTMS: держит связь, `SetDesired(TrainerCommand)` + цикл команд, Indoor Bike Data, `ReleaseAsync` | `Ble/TrainerClient.cs` (WinRT) |
| `IClickDevice` | правая Click v2: нажатия и отпускания, заряд, keep-alive RESET, пока `KeepAwakeWhen()` | `Ble/ClickClient.cs` (WinRT) |
| `IPowerMeterDevice` | измеритель мощности: мощность и каденс | `Ble/PowerMeterClient.cs` (WinRT) |
| `IMdnsAdvertiser` | объявляет DirCon (`_wahoo-fitness-tnp._tcp` со своей записью хоста) и OpenBikeControl | `Net/MdnsAdvertiser.cs` (`dns-sd.exe`) |
| `IScreen` | размер основного экрана, снимок прямоугольника в BGRA, JPEG всего экрана | `WinScreen` (GDI) |
| `IPointer` | щелчок в точке с возвратом курсора | `WinPointer` (SetCursorPos + SendInput) |
| `IKeyboard`, `IForegroundApp` | клавиши; имя процесса на переднем плане | `WinKeyboard`, `WinForeground` |

| Файл ядра | Что внутри |
|---|---|
| `Engine/BridgeEngine.cs` | движок: виртуальный станок для MyWhoosh, ERG, передачи, Click, повороты, окно (`Overlay()`), `Status()` |
| `JunctionChooser.cs` + `JunctionDetector.cs` | развилки: найти плитки на снимке, щёлкнуть нужную, проверить, что выбралась |
| `DirCon/*`, `ObcServer.cs` | сервер Wahoo Direct Connect (виртуальный станок FTMS + Cycling Power) и OpenBikeControl |
| `Ftms.cs`, `CyclingPower.cs`, `ZwiftClick.cs`, `TrainerCommand.cs` | протоколы FTMS, Cycling Power, Zwift Click v2 |
| `Gears.cs` | передачи и физика, режим `TrainerSim` |
| `BridgeConfig.cs`, `BridgeState.cs`, `OverlayState.cs`, `Log.cs` | настройки, состояние, что показывает окно, лог |

Как подключено в Windows-приложении (`BridgeApp.cs`): `new BridgeEngine(cfg, new WindowsPlatform())`, затем
`engine.Start()`; окно с передачей рисует `engine.Overlay()`, значки над плитками берут `engine.Junctions.Find()`.
Тесты `JunctionChooserTests` гоняют логику развилок через подставные `IScreen`/`IPointer` — по ним видно,
как подменять платформу.

`ControlServer.cs` / `ControlClient.cs` (команды работающему мосту по TCP на localhost) тоже переносимы, хоть
и лежат в приложении. Папка данных — `Environment.SpecialFolder.ApplicationData` + `TrainerBridge`; на macOS это,
скорее всего, `~/.config/TrainerBridge/` (проверить на месте; для Mac-приложения уместнее `~/Library/Application Support`).

## Что нужно для Mac

Отдельное приложение (например, `src/TrainerBridge.Mac`, `net10.0-macos` или Avalonia) со своим `IPlatform`:

| Что | Windows сейчас | На Mac |
|---|---|---|
| Bluetooth LE | `Ble/*` (WinRT), команды `scan`/`*-test` в `Tests.cs` | CoreBluetooth (привязки .NET для macOS или кроссплатформенная библиотека BLE); протокол — из `ZwiftClick.cs`/`Ftms.cs`, поведение — как в `ClickClient`/`TrainerClient` |
| mDNS | `Net/MdnsAdvertiser.cs`: дочерний `dns-sd.exe`, процесс привязан к job object | `dns-sd` встроен в macOS (`/usr/bin/dns-sd`, те же `-P` и `-R`); вместо job object — убивать дочерний процесс при выходе. Или `NSNetService` / `DNSServiceRegister` |
| Значок в трее, окно с передачей | `TrayContext` в `BridgeApp.cs`, `Ui/OverlayForm.cs` | значок в строке меню (`NSStatusItem`) и окно без рамки поверх всех, не забирающее фокус и пропускающее клики |
| Значки над плитками | `Ui/JunctionHints.cs` | такое же окно поверх всех; логика — `engine.Junctions.Find()` раз в ~300 мс |
| Снимок экрана, щелчок | `WinScreen`, `WinPointer` | ScreenCaptureKit (или `CGWindowListCreateImage`), `CGEventPost` |
| Клавиатура | `WinKeyboard` (SendInput) | можно пустую: MyWhoosh на Windows программные нажатия всё равно не видит |
| Консоль у WinExe, установка по SSH | `Program.cs` (`AttachConsole`), `scripts/laptop.ps1` | не нужно |

## Грабли, которые важны и на Mac

### Bluetooth
- **macOS не показывает Bluetooth-адреса устройств.** CoreBluetooth выдаёт свой идентификатор периферии (UUID,
  свой на каждом компьютере). `TrainerAddress` / `ClickAddress` там не подойдут: искать станок по сервису FTMS
  `0x1826` в рекламе, правую Click v2 — по данным производителя Zwift (`0x094A`, первый байт `0x0A`;
  левая — `0x0B`), и запоминать идентификатор CoreBluetooth в настройках (как сейчас делает `scan`, только
  с UUID вместо адреса).
- **Click v2 засыпает через ~66 с без нажатий**, рукопожатие и чтения его не будят. Мост раз в ~50 с после
  подключения шлёт RESET (опкод `0x18` в sync RX), ручка перезагружается и через 3–5 с снова на связи.
  На Windows помогает то, что сессия GATT не закрывается на время сна и Windows переподключает ручку сама,
  а свежее подключение к только что проснувшейся ручке часто не проходит. На CoreBluetooth аналог —
  не отменять `connect` на периферию: запрос на подключение не истекает и сработает, когда ручка появится.
  После переподключения нужно заново подписаться на характеристики и повторить рукопожатие.
- **Заряд Click**: характеристика Battery Level всегда отдаёт 100 %, настоящий заряд — в сообщениях `0x19`
  (protobuf, поле 2), ступеньками по 12,5 %.
- **D500 V2 рвёт первое подключение примерно через 2 с** — это поведение станка, короткие обрывы нужно терпеть.
- Станок держит одного управляющего: MyWhoosh не должна подключаться к нему напрямую, только к мосту.

### MyWhoosh и сеть
- MyWhoosh ищет мост через Bonjour: `_wahoo-fitness-tnp._tcp`, имя хоста в SRV-записи — как имя сервиса
  с дефисами, только IPv4, TXT `ble-service-uuids=0x1826,0x1818`, `serial-number` только из цифр.
  Подробности — в `PLAN.md` и `Net/MdnsAdvertiser.cs`.
- MyWhoosh не включает индикации на `2AD9`: ответ на команду Control Point нужно отдавать в ответе на запись
  (`ReplyInWriteResponse`).
- Уклоны (`SetSimulation`) MyWhoosh шлёт, только пока аватар едет, и вообще не шлёт, если Gradient выключен.
- Руление и кнопки — через OpenBikeControl (`_openbikecontrol._tcp`), в каждой сессии MyWhoosh нужно один раз
  нажать значок OpenBikeControl → Yes.

### Развилки
- Выбрать поворот можно только щелчком мыши по плитке: ни клавиши, ни кнопки OpenBikeControl (0x12/0x13
  MyWhoosh принимает, но ничего не делает), ни сообщения MyWhoosh Link для этого нет.
- `JunctionDetector` настроен по снимкам MyWhoosh на Windows при 1920×1080 (размеры — в долях высоты экрана).
  На Mac с Retina снимок будет в пикселях (×2), а окна и `CGEvent` работают в точках — не перепутать масштаб
  и начало координат (у `NSWindow` оно внизу слева, у `CGEvent` — вверху слева). Интерфейс MyWhoosh на Mac
  может отличаться: снять свои развилки (`ScreenshotOnLetterButtons: true` сохраняет снимок при нажатии
  Z/Y/A) и добавить их в `tests/TrainerBridge.Tests/Data`.
- После смены направления MyWhoosh показывает над плитками широкий баннер того же синего цвета — поиск это учитывает.

### Разрешения macOS
- Bluetooth (`NSBluetoothAlwaysUsageDescription` в Info.plist);
- «Локальная сеть» (macOS 15+ спрашивает её для Bonjour и TCP-сервера);
- «Запись экрана» — для снимка плиток;
- «Универсальный доступ» — для программного щелчка мышью.

## Тесты

Тестовый проект сейчас `net10.0-windows`: снимки развилок в `JunctionTests` читаются через System.Drawing.
Чтобы тесты шли на Mac: читать картинки кроссплатформенной библиотекой (ImageSharp, SkiaSharp) и вернуть проекту
`net10.0`, или вынести тесты со снимками в отдельный проект только для Windows. Остальные тесты (физика, FTMS,
DirCon, OpenBikeControl, Click) от Windows не зависят.
