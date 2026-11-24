# Trainer Bridge

*English summary: a small Windows tray app that lets MyWhoosh control a smart trainer through a virtual
FTMS trainer on the local network (Wahoo Direct Connect), adds its own virtual gears and junction turns on a
right Zwift Click v2, and passes ERG workouts through. Personal project, tested with a Van Rysel D500 V2.
The docs below are in Russian.*

Утилита для Windows-компьютера рядом со станком: MyWhoosh подключается к виртуальному станку «Trainer Bridge»
по сети (Direct Connect), а мост управляет настоящим станком по Bluetooth. Проверено на Van Rysel D500 V2
с Zwift Cog и правой ручкой Zwift Click v2.

- **ERG**: мощность из тренировки MyWhoosh передаётся станку как есть (до 1000 Вт).
- **Свободная езда**: свои 24 передачи с правой ручки Zwift Click v2: «+» — тяжелее, «B» — легче.
  Физику дороги считает сам станок (режим симуляции FTMS), а мост пересчитывает её параметры на выбранную передачу:
  сопротивление сразу отзывается на каденс, как на улице, а щелчок — одна команда станку. Каденс для этого не
  нужен: станок считает по скорости маховика, жёстко связанного с педалями через Zwift Cog. Если хочется точный
  каденс в MyWhoosh — подключите в ней Cadence к своему измерителю мощности.
- **Повороты на развилках**: Z — налево, Y — прямо, A — направо (мост щёлкает мышью по плитке MyWhoosh).
- Маленькое окно поверх всех окон показывает передачу и режим, значок в трее — меню и выход.

## Установка

Нужно:
- Windows 10/11 с Bluetooth LE;
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (для сборки — .NET 10 SDK);
- **Bonjour** (служба Apple; ставится, например, вместе с iTunes или пакетом Bonjour Print Services) — через него
  MyWhoosh находит мост в сети;
- станок с FTMS (управление мощностью и симуляцией) и правая ручка Zwift Click v2 (без неё работают ERG и передачи
  из меню трея).

Сборка и первый запуск:

```powershell
dotnet publish src\TrainerBridge -c Release -o out
out\TrainerBridge.exe scan 15     # разбудите станок (покрутите педали) и нажмите кнопку на Click
```

`scan` покажет найденные станки FTMS и ручки Zwift и напечатает адреса для настроек. Впишите их в
`%APPDATA%\TrainerBridge\config.json`:

```json
{
  "TrainerAddress": "F8:E4:E9:00:00:00",
  "ClickAddress": "CC:0A:DF:00:00:00",
  "RiderMassKg": 75
}
```

Потом запустите `out\TrainerBridge.exe` (без параметров — мост с окном и значком в трее) и настройте MyWhoosh
(ниже). Если Windows спросит про доступ к сети для TrainerBridge — разрешить для частной сети.

Калибровка режима передач (`TrainerSim*`, см. «Настройки») подобрана под D500 V2. На другом станке передачи будут
работать, но нагрузка может отличаться от расчётной — это можно подстроить по записи заезда `logs\ride-*.csv`.

## Как ездить

1. Запустить мост (удобно ярлыком на рабочем столе). Мост работает в трее; окно с номером передачи появляется
   в левом нижнем углу (над кнопкой Menu MyWhoosh), когда запущена MyWhoosh, и прячется, когда её закрыли.
   Точки внизу: станок / click / app (MyWhoosh). Зелёная — подключено, жёлтая — переподключается.
2. Запустить MyWhoosh. Она сама подключится к «Trainer Bridge» (после первой настройки, см. ниже), и после
   перезапуска моста тоже переподключается сама.
3. Ехать. В свободной езде режим SIM: передачи меняют нагрузку. В тренировке режим ERG: станок держит мощность
   из тренировки, передачи на неё не влияют. MyWhoosh шлёт уклон, только пока аватар едет, — до первых оборотов
   окно пишет «станок свободен». Если в MyWhoosh выключен Gradient, она уклоны не шлёт вовсе, и мост держит ровную
   дорогу с передачами.
4. Click сам выключается через 66 секунд без нажатий (так устроена ручка без приложения Zwift). Чтобы этого не было,
   мост (пока MyWhoosh подключена) примерно раз в 50 секунд шлёт ручке RESET (не посреди серии переключений): она
   перезагружается и через 3–5 секунд снова на связи, будить её не нужно. Нажатие в эти несколько секунд
   потеряется. Если ручка всё же уснула, первое нажатие её разбудит (Windows переподключает её сама за секунду),
   передачу меняют следующие нажатия. Заряд батарейки ручка сообщает ступеньками по 12,5 %; при 25 % и ниже окно
   предупреждает.
5. В тренировке (ERG) «+» и «B» меняют интенсивность на ±5 % (от 50 до 150 %), в окне видно «105 %  цель … W».
   Новая тренировка начинается со 100 %. Передача и интенсивность переживают перезапуск моста.
6. **Развилки.** Перед развилкой MyWhoosh показывает внизу плитки со стрелками: Z — налево, Y — прямо, A — направо.
   Мост находит плитку на экране и щёлкает по ней мышью (по-другому поворот в MyWhoosh не выбрать: ни клавиш,
   ни команды OpenBikeControl для этого нет), курсор возвращается на место. На верхнем краю каждой плитки мост
   рисует кружок цвета кнопки с её буквой (у уже выбранной плитки — тусклый). Если такого направления на развилке
   нет — ничего не происходит. Результат пишется в лог (`junction [straight] right: clicked Right … -> chosen`).
   Поиск плиток настроен по экрану 1920×1080.
   Без плиток Z и A, пока их держишь, смещают гонщика по дороге (кнопки 0x18/0x19 OpenBikeControl). Для этого
   один раз включить: экран подключений MyWhoosh → значок OpenBikeControl справа вверху → Yes.
7. **Меню MyWhoosh с ручки.** Когда на экране меню MyWhoosh (выбор профиля, устройства, главный экран, миры и
   маршруты, тренировки и категории, карточка тренировки, календарь и день в нём, настройки, пауза, итоги заезда,
   «Discard Ride?»), кнопки Click управляют им:
   - «+» / B — следующий / предыдущий пункт (зелёная рамка; на мирах и маршрутах — фокус самой MyWhoosh);
   - A — нажать выбранный пункт;
   - Y — главная кнопка экрана (Free Ride, Ride, Resume Ride, Load, Upload, Save…);
   - Z — назад (стрелка в углу, Cancel, No, Resume Ride).
   На пунктах кружки цвета кнопок: A на выбранном, «+» и B на тех, куда перейдёт рамка, Y и Z на своих кнопках;
   внизу экрана — подсказка словами. Окно с передачей в меню прячется.
   В заезде долгое нажатие Y (0,8 с) открывает меню паузы. Закрыть MyWhoosh — пункт «close MyWhoosh» в настройках
   (и на экране выбора профиля): A нужно нажать дважды, потому что MyWhoosh закрывается сразу, без вопроса.
   Logout и Reset H/W в навигацию не входят. Экраны узнаются по цветам в контрольных точках (снято на 1920×1080,
   MyWhoosh 6.3); если экран не узнан, кнопки работают как в заезде. `TrainerBridge.exe menu` — что мост видит сейчас.
8. После езды: значок в трее → «Выход (отпустить станок)». Если просто закрыть MyWhoosh, мост сам отпустит станок
   через 5 секунд.

BikeControl одновременно с мостом не запускать: Click и станок принимают только одно подключение.

## Первая настройка MyWhoosh

Settings → Equipment:
- **Virtual Shifting: Off** (передачи считает мост).
- **Direct Connect: On**, Auto Connect: On.
- **Reset H/W Save Data** — забыть старые устройства (иначе MyWhoosh будет пытаться подключиться к станку напрямую,
  а станок принимает только одного управляющего).

Потом, при запущенном мосте, в окне подключения устройств:
- **Smart Trainer / Controllable**: «Trainer Bridge» (значок сети / Direct Connect).
- **Power** и **Cadence**: тоже «Trainer Bridge».
- **Heart Rate**: пульсометр напрямую, как раньше.
- Измеритель мощности на велосипеде, если есть, подключать в MyWhoosh напрямую, мост его не трогает. Если хочется,
  чтобы мощность шла через мост, — `PowerMeterAddress` и `PowerSource: Auto` в настройках, а в MyWhoosh
  Power → Trainer Bridge.
- **Gradient** в Equipment смягчает уклоны, которые MyWhoosh присылает станку (50 % — вдвое, выключен — уклонов нет).
  Мост берёт присланный уклон как есть: для честных подъёмов поставить 100 %, для лёгких — 50 %.

## Настройки

`%APPDATA%\TrainerBridge\config.json` — только то, что нужно поменять (все ключи и значения по умолчанию —
в `config.defaults.json` рядом, мост пишет его при запуске).

- `TrainerAddress`, `ClickAddress`, `PowerMeterAddress` — Bluetooth-адреса (`TrainerBridge.exe scan`).
- `RiderMassKg` — масса гонщика с велосипедом, `StartGear` — передача после запуска.
- `PowerSource`: `Trainer` (по умолчанию, измеритель мост не трогает), `Auto` (измеритель, пока он шлёт данные,
  иначе станок), `Meter`.
- `GearMode`: `TrainerSim` (по умолчанию: станок в режиме симуляции, мост считает полную силу виртуального
  велосипеда на передаче — качение, уклон и воздух — при текущей скорости маховика и отдаёт её станку уклоном,
  несколько раз в секунду и сразу при щелчке), `Power` (мост задаёт станку мощность — ощущается как ERG)
  или `GradeOffset` (сдвиг уклона на `GradePerGear` %).
- Калибровка `TrainerSim` под D500 V2 (подобрана по записи заезда `logs\ride-*.csv`): `TrainerGearRatio` 2.6
  (скорость/каденс станка с Zwift Cog, видно в `status`), `TrainerSimMassKg` 85 (как станок отрабатывает уклон),
  `TrainerCwFactor` 0.26 (какую долю сопротивления воздуха из FTMS он применяет — поэтому воздух уходит уклоном).
- `GearRatios`, `CdA`, `Crr`, `GradeScale`, `MaxPowerW`, `WheelCircumferenceM` — физика передач.
  На ровном при 90 об/мин: 1-я передача ≈ 10 Вт, 12-я ≈ 130 Вт, 24-я — упор в `MaxPowerW`.
- `JunctionClicks: false` — не выбирать повороты; `ClickJunction` — какие кнопки какому направлению;
  `JunctionHints: false` — без кружков над плитками; `ClickButtonColors` — их цвета;
  `ClickObcButtons` — что кнопки делают без развилки.
- `OverlayCorner`: `BottomLeft` (по умолчанию), `TopLeft`, `TopRight`, `BottomRight`; `ShowOverlay: false` — без окна;
  `OverlayOnlyWithMyWhoosh: false` — показывать окно всегда.
- `ClickKeepAlive`: `Reset` (по умолчанию, RESET через `ClickKeepAliveSeconds` = 50 с после подключения ручки)
  или `None` (ручка засыпает через 66 с). Частые перезагрузки быстрее сажают батарейку Click.
- `ErgIntensityStep` / `ErgIntensityMin` / `ErgIntensityMax` — шаг и пределы интенсивности в ERG.
- `MenuNavigation: false` — кнопки Click в меню MyWhoosh не трогать; `MenuLongPressMs` — сколько держать Y в заезде,
  чтобы открыть меню паузы.
- `ScreenshotOnLetterButtons: true` — для отладки: снимок экрана в `logs\shots` при нажатии Z/Y/A;
  `HintsInCaptures: true` — подсказки попадают на снимки (обычно они из снимков исключены, чтобы не мешать распознаванию).

Логи: `%APPDATA%\TrainerBridge\logs\bridge-ГГГГ-ММ-ДД.log` (каждая команда MyWhoosh пишется в лог),
`ride-ГГГГ-ММ-ДД.csv` — заезд по секундам (передача, уклон, мощность, каденс).

## Команды

```powershell
TrainerBridge.exe                       # мост с окном и треем
TrainerBridge.exe scan 15               # найти станок и Click, подсказать адреса для config.json
TrainerBridge.exe status                # состояние работающего моста
TrainerBridge.exe gear up|down|12       # переключить передачу у работающего моста
TrainerBridge.exe junction [left|straight|right]   # что видно на экране / щёлкнуть плитку
TrainerBridge.exe menu                  # какой экран MyWhoosh мост узнал, его пункты и выбранный
TrainerBridge.exe press +|b|a|y|z [мс]  # нажать кнопку Click (для проверки меню и развилок)
TrainerBridge.exe click X Y / probe X Y # щёлкнуть в точку MyWhoosh / цвет пикселя (составление карты меню)
TrainerBridge.exe log 50                # хвост лога работающего моста
TrainerBridge.exe trainer-test info     # возможности станка (без нагрузки)
TrainerBridge.exe click-test 60         # нажатия Click в консоль
```

Команды `trainer-test power|sim ... --yes` меняют нагрузку станка — только когда на велосипеде кто-то крутит
и MyWhoosh не подключена к станку. Мост при этом должен быть закрыт (станок и Click держат одно подключение).

## Разработка

```powershell
dotnet test                                   # юнит-тесты (физика, FTMS, DirCon, Click, поиск плиток развилки)
```

Если мост стоит на другом компьютере (у ТВ), `scripts\laptop.ps1` собирает здесь и работает с ним по SSH
(имя хоста из `~/.ssh/config`: параметр `-HostAlias`, переменная `TRAINER_BRIDGE_HOST` или файл
`scripts\laptop.host`, он не в git):

```powershell
.\scripts\laptop.ps1 -Deploy -Start           # собрать, поставить на тот компьютер и запустить в сессии пользователя
.\scripts\laptop.ps1 -Status                  # состояние моста (станок, Click, MyWhoosh)
.\scripts\laptop.ps1 -Logs -Tail 100 [-Follow]
.\scripts\laptop.ps1 -Summary -Since 17:00:00 # обрывы и переподключения в логе после заезда
.\scripts\laptop.ps1 -Run 'trainer-test info' # проверки по SSH: trainer-test, click-test, meter-test, dircon-probe
.\scripts\laptop.ps1 -Screenshot              # снимок экрана в .\screenshots
.\scripts\laptop.ps1 -Shortcut                # ярлык на рабочем столе
```

Устройство: `src/TrainerBridge.Core` — всё без привязки к ОС, включая движок (`Engine/BridgeEngine.cs`): FTMS,
DirCon-сервер, OpenBikeControl, протокол Click, физика передач, развилки; операционная система нужна ему только
через интерфейсы `Platform/IPlatform.cs`. `src/TrainerBridge` — их реализация для Windows (`Platform/WindowsPlatform.cs`:
BLE на WinRT, mDNS через Bonjour `dns-sd`, снимок экрана и мышь), окно, трей и команды,
`tests/TrainerBridge.Tests` — xUnit (снимки развилок MyWhoosh в `Data/`). План, проверенные факты о протоколах
и устройствах — `PLAN.md`. Что завязано на Windows и что нужно для версии под macOS — [docs/macos.md](docs/macos.md).

Протоколы Zwift Click и OpenBikeControl разобраны по открытым исходникам BikeControl и qdomyos-zwift; код
отсюда свой, их файлы не копировались (у BikeControl некоммерческая лицензия, у qdomyos-zwift — GPL-3.0).
