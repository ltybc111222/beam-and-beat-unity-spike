# Unity-половина спайка: сборка

Мини-сцена на Unity 6.3 LTS (6000.3.28f1) и штатном URP для сравнения движков по цифрам на телефоне.
Проект целиком в коде: редактора Unity локально нет, APK собирает GitHub Actions (GameCI).

Это зеркало для сборки. Исходники ведутся в основном репозитории игры, сюда копируется только каталог `unity/`.

## Что здесь лежит

- `unity/Assets/Resources/Spike/room.json` — сцена: коробки комнаты, герой, источники света.
- `unity/Assets/Scripts/SpikeScene.cs` — собирает сцену при запуске и пишет статистику в logcat (`BEAMBEAT STAT {json}`).
- `unity/Assets/Editor/SpikeBuild.cs` — сборка без редактора: создаёт ассет URP, материалы, сцену, настройки Android.
- `.github/workflows/unity-spike.yml` — сборка APK.

## Сборка

Запускается при изменении `unity/**` в `main` или вручную (Actions → «Unity-спайк» → Run workflow).
APK лежит в артефактах запуска: `beambeat-unity-spike-apk`. Нужны секреты репозитория `UNITY_LICENSE`,
`UNITY_EMAIL`, `UNITY_PASSWORD`. Без них сборка останавливается на первом шаге и активацию лицензии не трогает.

## Запуск на телефоне

```bash
adb install -r Android.apk
adb shell cmd package resolve-activity --brief org.beambeat.unityspike      # имя активности
adb shell am start -n org.beambeat.unityspike/<активность> --es params "scale=0.7&mult=1"
adb logcat -s Unity | grep BEAMBEAT
```

Параметры: `scale` (доля родного разрешения), `particles`, `mult=N` (сцена N раз за кадр, чтобы GPU работал до упора),
`off=particles,mirror,water,hero,bloom,shadows`, `hud=0`.
