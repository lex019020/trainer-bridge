# Trainer Bridge — план личной утилиты: ERG и свои передачи с Zwift Click v2 для MyWhoosh

План для отдельной сессии Claude Code. Составлен 2026-11-13 по результатам живой проверки на ноутбуке у ТВ.
Утилита только для себя: не публикуется и не продаётся.

## Цель

Маленькая программа для Windows на ноутбуке у ТВ, которая заменяет платные функции BikeControl:

1. **ERG работает.** Тренировки MyWhoosh держат заданную мощность на станке.
2. **Свои виртуальные передачи с правой ручки Zwift Click v2** в свободной езде: «+» вверх, «B» вниз.
   Разница между самой лёгкой и самой тяжёлой передачей должна чувствоваться сразу.

Сама MyWhoosh 6.3 станком Van Rysel D500 V2 не управляет (передачи 1–30 ничего не меняют, ERG тоже).
Почему — не выяснено, и чинить это не нужно: MyWhoosh будет подключаться к нашему виртуальному станку.

## Что уже проверено (2026-11-13)

### Ноутбук у ТВ
- Доступ: `ssh trainer-laptop` с компьютера разработчика (алиас в `~/.ssh/config`, вход по ключу).
  Пользователь `user` — администратор, SSH-сессия повышенная.
- Windows 11 Enterprise LTSC (без Microsoft Store), PowerShell 5.1, установлены .NET 10 runtime и WindowsDesktop 10,
  Intel Wireless Bluetooth, Apple Bonjour (служба запущена), winget. Сеть Ethernet, профиль Private, IP 192.168.1.20 (DHCP).
- **Bluetooth LE работает прямо из SSH-сессии** (WinRT API, проверено). Окна (GUI) — только в интерактивной сессии
  пользователя: запуск через одноразовую задачу планировщика с `LogonType Interactive`
  (образец — `Invoke-InUserSession` в `another project's deploy script`).
- PowerShell через SSH удобно передавать как `-EncodedCommand` (UTF-16LE в base64) — так не ломаются кавычки и `$`.

### Устройства
| Устройство | BLE-адрес | Что важно |
|---|---|---|
| Станок Van Rysel D500 V2, имя `D500V2-5142` | `F8:E4:E9:00:00:01` | FTMS `0x1826`, Cycling Power `0x1818`, CSC `0x1816`, Device Info, Nordic DFU, служба Zwift `00000001-19ca-4651-86e5-fa29dcdd09d1`, `8ce5cc01-0a4d-11e9-ab14-d663bd873d93`, Nordic UART `6e400001-…` |
| Zwift Click v2, правая ручка, имя `Zwift Click` | `CC:0A:DF:00:00:01` | служба `0000fc82-0000-1000-8000-00805f9b34fb`; левую ручку не используем (ей нужна разблокировка через Zwift) |
| Измеритель мощности на велосипеде, имя `PM0001` | `00:00:00:00:00:02` | Cycling Power + служба производителя `5b774111-d526-7b9a-4ae7-e59d015d79ed`; необязателен |
| Пульсометр `Think 0044181` | — | MyWhoosh подключает его сама, нас не касается |

### FTMS станка (прочитано и проверено вживую)
- Характеристики: `2AD9` Control Point (Write, WriteWithoutResponse, Indicate), `2AD2` Indoor Bike Data (Notify),
  `2ADA` Machine Status (Notify), `2AD6` диапазон сопротивления, `2AD5`, `2AD8` диапазон мощности, `2ACC` Feature.
- Target features `0x0000A00C`: ResistanceTarget, PowerTarget, IndoorBikeSimulation, SpinDown. Machine features `0x00004003`.
- Мощность 0..1500 Вт, шаг 1. Сопротивление 0..10, шаг 0.1.
- **Живой тест с ноутбука** (MyWhoosh закрыта, человек крутит): Request Control → success; Start → success;
  Set Target Power 100 Вт → мощность держалась 99–101 Вт при каденсе 79–101; 250 Вт → 241–253 Вт при каденсе 63–86;
  Set Indoor Bike Simulation → success; Reset → управление отпущено. Разницу человек почувствовал.
- Готовый рабочий код: `reference/ftmsprobe/Program.cs` (подключение по адресу, чтение, подписка, запись в Control Point,
  разбор Indoor Bike Data и Machine Status). Брать за основу.

### MyWhoosh 6.3.0 (MSIX)
- **Открывает FTMS станка монопольно**: пока MyWhoosh подключена к станку, наш `OpenAsync(SharedReadAndWrite)` получает
  `SharingViolation`. Значит, мост должен занять станок первым, а MyWhoosh не должна подключаться к реальному D500.
- Настройки → Equipment: Virtual Shifting On, Direct Connect On, Auto Connect On, ANT+ Off, Gradient 50 %, Gear Step Size 50 %,
  есть кнопка «Reset H/W Save Data» (сбросить сохранённые устройства).
- Direct Connect — это подключение станков по сети (протокол Wahoo DirCon). Через него MyWhoosh увидит наш мост.
- MyWhoosh ищет сетевые устройства через Bonjour (без Bonjour она не нашла BikeControl).

### BikeControl 7.5
- Стоит в `%LOCALAPPDATA%\Programs\BikeControl`. Куплена версия Base, передачи — подписка Pro.
- С управлением станком через BikeControl всё работает, то есть схема «MyWhoosh → виртуальный станок → реальный станок»
  на этом ноутбуке рабочая.
- **Одновременно с мостом не запускать**: Click принимает только одно подключение, станок тоже держит один управляющий.

## Архитектура

```
Zwift Click v2 (правая) ──BLE──►┌────────────────┐──BLE FTMS──► Van Rysel D500 V2
                                │ trainer-bridge │
Измеритель PM0001 (по желанию) ─►│  (ноутбук)     │
                                └───────▲────────┘
                                        │ DirCon по TCP, mDNS _wahoo-fitness-tnp._tcp
                                        │
                                    MyWhoosh (Direct Connect)
```

- Мост — BLE-центральное устройство для Click и станка (WinRT `Windows.Devices.Bluetooth`) и DirCon-сервер,
  который показывает MyWhoosh виртуальный FTMS-станок «Trainer Bridge».
- В MyWhoosh: Virtual Shifting **Off**, подключить «Trainer Bridge» через Direct Connect как управляемый станок.
  Реальный D500 из сохранённых устройств MyWhoosh убрать («Reset H/W Save Data» и подключить заново только нужное).

## Поведение

### ERG (тренировки)
MyWhoosh шлёт Set Target Power → мост передаёт на станок как есть, с ограничением 0..1000 Вт.
Передачи в ERG на мощность не влияют (как у Zwift), только пишутся в лог.

### SIM (свободная езда) — свои передачи
MyWhoosh шлёт Set Indoor Bike Simulation (ветер, уклон, crr, cw). Мост считает целевую мощность с учётом передачи
и шлёт станку Set Target Power:

- скорость виртуальная: `v = cadence / 60 × gear_ratio × wheel_circumference` (окружность по умолчанию 2.105 м);
- мощность: `P = (m·g·(crr·cos θ + sin θ) + 0.5·ρ·CdA·(v + w)²) · v`, где `θ = atan(grade × gradient_factor)`,
  `m` — вес гонщика с велосипедом (настройка, по умолчанию 85 кг), `ρ` = 1.225, `CdA` берётся из `cw` MyWhoosh
  или из настройки;
- сглаживание (экспоненциальное среднее и ограничение скорости изменения), пределы 0..1000 Вт,
  при каденсе < 20 — лёгкая нагрузка;
- запасной режим (флаг в настройках): вместо мощности слать станку симуляцию со смещённым уклоном
  `grade + k × (gear − neutral)`. Сравнить ощущения и оставить лучший.

Таблица передач: 24 передачи, передаточные отношения примерно от 0.75 до 5.5 (как у виртуальных передач Zwift),
старт с 12-й. «+» вверх, «B» вниз, удержание — повтор (по желанию).

### Данные в MyWhoosh
- Indoor Bike Data примерно 4 раза в секунду: мощность (со станка или с измерителя PM0001 — настройка), каденс,
  скорость (виртуальная).
- Ответы Control Point по FTMS (`0x80`, код запроса, результат): Request Control, Reset, Start/Stop, Set Target Power,
  Set Indoor Bike Simulation, Set Target Resistance (передать или ответить «не поддерживается»), Wheel Circumference,
  Spin Down (не поддерживается — калибровка делается в OneLap Fit).
- Machine Status (target power changed и т. п.) — если MyWhoosh его ждёт.

### Безопасность
- При выходе, падении или отключении MyWhoosh — Reset на станок (отпустить управление).
- Сторожевой таймер: если от MyWhoosh долго нет команд, перейти на лёгкую ровную симуляцию.
- Ограничение мощности сверху.

### Номер передачи на экране
MyWhoosh наш номер передачи не покажет. Маленькое окно поверх всех (WinForms, без рамки, полупрозрачное):
номер передачи и режим ERG/SIM. Плюс значок в трее (по желанию) и лог в файл.

## Протокол Zwift Click v2 (правая ручка, без разблокировки)

Источник — исходники BikeControl (`github.com/OpenBikeControl/bikecontrol`). Версии после тега `gpl3` идут под
Non-Commercial License (личное некоммерческое использование), более ранние — под GPL-3.0. Писать свой код на C#,
не копировать файлы целиком. Нужные файлы: `lib/bluetooth/devices/zwift/constants.dart`, `zwift_device.dart`,
`zwift_ride.dart`, `zwift_clickv2_right_side.dart`, `controller_keep_alive.dart`.

- Служба `0000fc82-0000-1000-8000-00805f9b34fb`. Характеристики: async `00000002-19ca-4651-86e5-fa29dcdd09d1`
  (Notify), sync RX `00000003-19ca-4651-86e5-fa29dcdd09d1` (Write without response),
  sync TX `00000004-19ca-4651-86e5-fa29dcdd09d1` (Indicate).
- Рукопожатие: подписаться на async (notify) и sync TX (indicate), записать в sync RX `52 69 64 65 4F 6E` («RideOn»).
  Ответ правой ручки Click v2 — «RideOn» + `02 03`.
- Сообщения: первый байт — опкод. Кнопки приходят опкодом CONTROLLER_NOTIFICATION (точное значение взять из
  enum `Opcode` в BikeControl; у Zwift Ride это `0x23`). Дальше protobuf `RideKeyPadStatus`, поле 1 — `buttonMap` (varint).
  Кнопка нажата, когда её бит **равен 0** (`PlayButtonStatus.ON = 0`) — проверить вживую.
  Нужные биты: `B_BTN = 0x00020`, `SHFT_UP_R_BTN = 0x01000` (это «+»). Ловить фронт нажатия.
- Батарея — отдельный опкод. Нужен ли keep-alive правой ручке, посмотреть в `controller_keep_alive.dart`;
  проверить заезд 30+ минут без обрывов. Click засыпает без нажатий — переподключаться, когда он снова появится.

## DirCon-сервер (Direct Connect в MyWhoosh)

- **mDNS**: зарегистрировать `_wahoo-fitness-tnp._tcp` на своём TCP-порту (например, 36866) с TXT:
  `ble-service-uuids` (FTMS `0x1826`, возможно и `0x1818`), `mac-address`, `serial-number`.
  Bonjour установлен, поэтому проще всего — дочерний процесс `dns-sd.exe -R …` (проверить, что он есть в System32)
  или P/Invoke `dnssd.dll` `DNSServiceRegister`. Запасной вариант — Windows `DnsServiceRegister` из `dnsapi.dll`.
- **Протокол** (сверить по `src/devices/dircon/` в `github.com/cagnulein/qdomyos-zwift`, GPL-3.0, и по константам BikeControl):
  заголовок 6 байт — версия = 1, id сообщения, номер последовательности, код ответа, длина (uint16 big-endian), дальше данные.
  Сообщения: `0x01` Discover Services, `0x02` Discover Characteristics, `0x03` Read, `0x04` Write,
  `0x05` Enable Notifications, `0x06` Notification (от сервера без запроса). UUID — 16 байт.
  Коды ответа: 0 — успех, 5 — операция не поддерживается, 7 — неизвестная версия протокола.
- Показывать службу FTMS `0x1826` с характеристиками `2ACC`, `2AD2`, `2AD6`, `2AD8`, `2AD9`, `2ADA`
  (возможности — как у реального станка: PowerTarget, ResistanceTarget, IndoorBikeSimulation).
  Cycling Power / CSC добавлять, только если MyWhoosh без них не подключается.
- MyWhoosh подключалась к BikeControl по LAN-адресу ноутбука (192.168.1.20), не по 127.0.0.1. Если Windows Firewall
  помешает — правило для нашего exe на профиле Private (одно окно UAC; спросить пользователя).
- Логировать каждую команду MyWhoosh в Control Point — это главный инструмент отладки.

## Технологии и структура

- .NET 10, C#, `net10.0-windows10.0.19041.0`; WinRT BLE; `TcpListener`; WinForms для окна с передачей.
  Одна framework-dependent сборка (нужные runtimes на ноутбуке есть).
- `TrainerBridge` — приложение; `TrainerBridge.Core` — чистая логика (кодирование FTMS, DirCon, разбор Click,
  физика передач); `TrainerBridge.Tests` — xUnit.
- Настройки — `%APPDATA%\TrainerBridge\config.json`: адреса станка и Click, вес, окружность колеса, таблица передач,
  коэффициент уклона, максимум мощности, сглаживание, источник мощности. Логи — `%APPDATA%\TrainerBridge\logs`.
- `deploy.ps1`: собрать на компьютере разработчика, скопировать по `scp` на `trainer-laptop`,
  перезапустить через задачу планировщика в интерактивной сессии (как `dev-laptop.ps1` в репозитории another project).

## Этапы (каждый заканчивается живой проверкой на ноутбуке)

0. **Проект.** Папка `D:\vs_repos\trainer-bridge`, `git init`, только локально (спросить, нужен ли приватный репозиторий
   на GitHub). Взять `reference/ftmsprobe` за основу.
1. **Клиент станка.** Подключение по адресу, монопольное открытие FTMS, Request Control, мощность и симуляция,
   разбор Indoor Bike Data. Команда `trainer-test`. Активные тесты — только когда человек сказал, что сидит и крутит.
2. **Клиент Click.** Подключение, рукопожатие, лог нажатий. Команда `click-test`: человек жмёт «+» и «B» — в логе видно.
3. **Передачи и физика.** Юнит-тесты: на ровном при 90 об/мин 1-я и 24-я передачи дают явно разную мощность
   (порядка 60 и 400 Вт).
4. **DirCon и mDNS.** MyWhoosh видит «Trainer Bridge» в Direct Connect, показывает мощность и каденс;
   в тренировке ERG станок держит мощность.
5. **SIM и передачи вместе.** В свободной езде передачи меняют нагрузку, окно показывает номер передачи.
6. **Надёжность.** Переподключения (станок и Click засыпают), отпускание управления при выходе, порядок запуска
   (сначала мост, потом MyWhoosh), ярлык и, по желанию, автозапуск.
7. **Инструкция для MyWhoosh.** Virtual Shifting Off, Direct Connect On, «Reset H/W Save Data», подключить
   «Trainer Bridge» (станок, мощность, каденс), пульсометр напрямую, измеритель PM0001 по желанию,
   BikeControl закрыт (удалять ли — решает пользователь).

## Как проверять по SSH

- BLE-команды можно гонять прямо из SSH. Окно с передачей — только через задачу планировщика в сессии пользователя.
- Снимок экрана ноутбука: одноразовая задача планировщика запускает
  `conhost.exe --headless powershell.exe -NoProfile -WindowStyle Hidden -EncodedCommand …` со скриптом
  (`SetProcessDPIAware`, `Graphics.CopyFromScreen` по `SystemInformation.VirtualScreen`, сохранить PNG в `%TEMP%`),
  потом `scp` к себе и удалить файл на ноутбуке.
- Активные тесты меняют сопротивление станка: только по команде человека, когда он на велосипеде,
  и когда MyWhoosh не держит реальный станок.
- **Не выводить секреты**: `GameData.sav` MyWhoosh хранит пароль от аккаунта (в Base64), `shared_preferences.json`
  BikeControl — токены входа. Эти файлы не печатать.

## Вопросы к пользователю в начале сессии

- Название папки и нужен ли приватный репозиторий на GitHub.
- Сколько передач и какой диапазон (по умолчанию 24, как у Zwift), вес гонщика с велосипедом.
- Источник мощности в MyWhoosh: станок через мост или измеритель PM0001.
- Оставить BikeControl для сравнения или удалить.

## Готово, когда

Запуск моста ярлыком → запуск MyWhoosh. В свободной езде «+» и «B» меняют передачу, она видна в окне, и нагрузка
между самой лёгкой и самой тяжёлой передачей явно разная. В тренировке ERG держит заданную мощность.
При выходе станок отпущен. Заезд на час без обрывов связи.
