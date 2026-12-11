# Unity-половина спайка: сборка

Мини-сцена на Unity 6.3 LTS (6000.3.28f1) и штатном URP для сравнения движков по цифрам на телефоне.
Проект целиком в коде: редактора Unity локально нет, APK и приложение для macOS собирает GitHub Actions (GameCI).

Это зеркало для сборки. Исходники ведутся в основном репозитории игры, сюда копируется только каталог `unity/`.

## Что здесь лежит

- `unity/Assets/Resources/Spike/room.json` — сцена: коробки комнаты, герой, источники света.
- `unity/Assets/Scripts/SpikeScene.cs` — собирает сцену при запуске и пишет статистику в журнал (`BEAMBEAT STAT {json}`).
- `unity/Assets/Scripts/SpikePhotons.cs` и `unity/Assets/Resources/Spike/Photons.compute` — свет фотонами (compute-шейдер).
- `unity/Assets/Editor/SpikeBuild.cs` — сборка без редактора: создаёт ассет URP, материалы, сцену, настройки Android и macOS.
- `.github/workflows/unity-spike.yml` — сборка APK и приложения для macOS.

## Сборка

Запускается при изменении `unity/**` в `main` или вручную (Actions → «Unity-спайк» → Run workflow).
В артефактах запуска лежат `beambeat-unity-spike-apk` и `beambeat-unity-spike-mac`. Нужны секреты репозитория `UNITY_LICENSE`,
`UNITY_EMAIL`, `UNITY_PASSWORD`. Без них сборка останавливается на первом шаге и активацию лицензии не трогает.

## Запуск на телефоне

```bash
adb install -r Android.apk
adb shell cmd package resolve-activity --brief org.beambeat.unityspike      # имя активности
adb shell am start -n org.beambeat.unityspike/<активность> --es params "scale=0.7&mult=1"
adb logcat -s Unity | grep BEAMBEAT
```

Параметры: `scale` (доля родного разрешения), `particles`, `mult=N` (сцена N раз за кадр, чтобы GPU работал до упора),
`off=particles,mirror,water,hero,bloom,shadows,photons`, `photons=65536`, `bounces=1`, `settle=0` (считать свет каждый кадр),
`shot=N` (снимок экрана на N-й секунде), `quit=N`, `hud=0`.

## Запуск на Mac

```bash
tar -xzf beambeat-unity-spike-mac.tar.gz
xattr -cr BeamBeat.app && codesign --force --deep --sign - BeamBeat.app
"BeamBeat.app/Contents/MacOS/BeamBeat Unity Spike" -params "scale=1&cap=0&shot=8&quit=12"
grep BEAMBEAT ~/Library/Logs/BeamBeat/"BeamBeat Unity Spike"/Player.log
```

`cap=0` снимает ограничение 60 кадров.

## Зал на iPad/iPhone без платного аккаунта Apple

Run workflow → target `ios`. Задание «Xcode-проект зала» (Linux, GameCI, `SpikeBuild.HallIOS`) делает Xcode-проект,
задание «.ipa зала без подписи» (macOS, `xcodebuild` с `CODE_SIGNING_ALLOWED=NO`) — артефакт `beambeat-hall-ipa`.
Фотосканы бетона CC0 сборка качает сама (`unity/tools/fetch-scans.sh`). Модели героя и клипов Mixamo в зеркале нет:
герой собирается из примитивов и стоит без анимации.

Установка: `.ipa` подписывается на Mac бесплатным Apple ID (например, Sideloadly) и ставится по кабелю. На устройстве
включить «Режим разработчика» (Настройки → Конфиденциальность и безопасность) и доверять профилю разработчика
(Настройки → Основные → VPN и управление устройством). Бесплатная подпись живёт 7 дней, одновременно — до 3 приложений.
