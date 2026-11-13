# Trainer Bridge

Личная утилита для ноутбука у ТВ: MyWhoosh подключается к виртуальному станку «Trainer Bridge» по сети (Direct Connect),
а мост управляет настоящим Van Rysel D500 V2 по Bluetooth.

- **ERG**: мощность из тренировки MyWhoosh передаётся станку как есть (до 1000 Вт).
- **Свободная езда**: свои 24 передачи с правой ручки Zwift Click v2: «+» — тяжелее, «B» — легче.
  Мост считает нужную мощность из уклона MyWhoosh, каденса и передачи и задаёт её станку.
- Маленькое окно поверх всех окон показывает передачу и режим, значок в трее — меню и выход.

## Как ездить

1. Ярлык **Trainer Bridge** на рабочем столе. В левом нижнем углу (над кнопкой Menu MyWhoosh) появится окно
   с номером передачи. Точки внизу: станок / click / app (MyWhoosh). Зелёная — подключено.
2. Запустить MyWhoosh. Она сама подключится к «Trainer Bridge» (после первой настройки, см. ниже), и после
   перезапуска моста тоже переподключается сама.
3. Ехать. В свободной езде режим SIM: передачи меняют нагрузку. В тренировке режим ERG: станок держит мощность
   из тренировки, передачи на неё не влияют. MyWhoosh шлёт уклон, только пока аватар едет, — до первых оборотов
   окно пишет «станок свободен».
4. Click выключается через 66 секунд без нажатий (так устроена ручка без приложения Zwift). Нажатие будит его,
   но само это нажатие передачу не меняет; иногда нужно нажать ещё раз. Точка «click» зелёная — можно переключать.
5. После езды: значок в трее → «Выход (отпустить станок)». Если просто закрыть MyWhoosh, мост сам отпустит станок
   через 5 секунд.

BikeControl одновременно с мостом не запускать: Click и станок принимают только одно подключение.

## Первая настройка MyWhoosh

Settings → Equipment:
- **Virtual Shifting: Off** (передачи считает мост).
- **Direct Connect: On**, Auto Connect: On.
- **Reset H/W Save Data** — забыть старые устройства (иначе MyWhoosh будет пытаться подключиться к станку напрямую).

Потом, при запущенном мосте, в окне подключения устройств:
- **Smart Trainer / Controllable**: «Trainer Bridge» (значок сети / Direct Connect).
- **Power** и **Cadence**: тоже «Trainer Bridge».
- **Heart Rate**: пульсометр напрямую, как раньше.
- Измеритель мощности PM0001 в MyWhoosh **не** подключать: мост сам берёт мощность и каденс с него, когда он
  присылает данные (иначе — со станка).
- **Gradient** в Equipment смягчает уклоны, которые MyWhoosh присылает станку (50 % — вдвое). Мост берёт присланный
  уклон как есть: для честных подъёмов поставить 100 %, для лёгких — оставить 50 %.

Если Windows спросит про доступ к сети для TrainerBridge — разрешить для частной сети.

## Настройки

`%APPDATA%\TrainerBridge\config.json` — только то, что нужно поменять (все ключи и значения по умолчанию —
в `config.defaults.json` рядом). Пример:

```json
{
  "RiderMassKg": 75,
  "StartGear": 12,
  "PowerSource": "Auto",
  "GearMode": "Power"
}
```

- `PowerSource`: `Auto` (измеритель, пока он шлёт данные, иначе станок), `Trainer`, `Meter`.
- `GearMode`: `Power` (мощность по физике, по умолчанию) или `GradeOffset` (станку уходит симуляция со сдвигом уклона
  `GradePerGear` % на передачу).
- `GearRatios`, `CdA`, `Crr`, `GradeScale`, `MaxPowerW`, `WheelCircumferenceM` — физика передач.
  На ровном при 90 об/мин: 1-я передача ≈ 10 Вт, 12-я ≈ 130 Вт, 24-я — упор в `MaxPowerW`.
- `OverlayCorner`: `BottomLeft` (по умолчанию), `TopLeft`, `TopRight`, `BottomRight`; `ShowOverlay: false` — без окна.

Логи: `%APPDATA%\TrainerBridge\logs\bridge-ГГГГ-ММ-ДД.log` (каждая команда MyWhoosh пишется в лог).

## Разработка

```powershell
dotnet test                                   # юнит-тесты (физика, FTMS, DirCon, Click)
.\scripts\laptop.ps1 -Deploy -Start           # собрать, поставить на ноутбук и запустить в сессии пользователя
.\scripts\laptop.ps1 -Status                  # состояние моста (станок, Click, MyWhoosh)
.\scripts\laptop.ps1 -Logs -Tail 100 [-Follow]
.\scripts\laptop.ps1 -Run 'trainer-test info' # проверки по SSH: trainer-test, click-test, meter-test, dircon-probe
.\scripts\laptop.ps1 -Screenshot              # снимок экрана ноутбука в .\screenshots
.\scripts\laptop.ps1 -Shortcut                # ярлык на рабочем столе ноутбука
```

Команды `trainer-test power|sim ... --yes` меняют нагрузку станка — только когда на велосипеде кто-то крутит
и MyWhoosh не подключена к станку.

Устройство: `src/TrainerBridge.Core` — чистая логика (FTMS, DirCon, протокол Click, физика передач),
`src/TrainerBridge` — BLE (WinRT), DirCon-сервер, mDNS через Bonjour (`dns-sd -P`), окно и трей,
`tests/TrainerBridge.Tests` — xUnit. План и проверенные факты — `PLAN.md`.
