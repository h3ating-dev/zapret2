# Лазейка — GUI для zapret2 под Windows

Неофициальная графическая оболочка над [zapret2](https://github.com/bol-van/zapret2) (движок `winws2` от bol-van).
Сама ничего «не дурит»: проверяет, что заблокировано, подбирает метод из `data/strategies.json` и запускает `winws2`.

## Для пользователя

Скачать: **[Releases](https://github.com/h3ating-dev/lazeyka/releases)** → `Lazeyka-X.Y.Z-win-x64.zip`. Распаковать целиком, запустить `Lazeyka.exe`, нажать «Включить».

## Как это устроено

```
gui/
├── data/                  ← можно менять без пересборки программы
│   ├── services.json      ← сервисы: домены (хостлист) и адреса для проверки
│   ├── strategies.json    ← методы обхода в порядке перебора
│   └── lua/               ← свои Lua-скрипты (подключаются через lua_init)
└── src/Lazeyka/           ← код на C# / WPF (.NET 8)
    ├── Core/Checker.cs        проверка «как браузер»: DoH → TCP → TLS → скачать >64 КБ
    ├── Core/Selector.cs       автоподбор метода для каждого сервиса
    ├── Core/ConfigBuilder.cs  сборка командной строки winws2
    ├── Core/Engine.cs         запуск/остановка winws2, сторож
    ├── Core/DataStore.cs      загрузка и проверка data/*.json, обновление с GitHub
    └── UI/                    окна, трей, темы
```

Программа при запуске скачивает свежие `services.json` и `strategies.json` из ветки `master` этого репозитория
(`raw.githubusercontent.com`, запасное зеркало — `cdn.jsdelivr.net`). Новые данные принимаются, **только если
`version` в файле больше**, чем у текущих.

## Как подкручивать, если метод перестал работать

**1. Ничего не делать.** Пользователь жмёт «Подобрать заново» — обычно находится другой рабочий метод из списка.

**2. Добавить новый метод** — без пересборки программы:

1. В `gui/data/strategies.json` добавьте запись в `strategies` (выше — значит раньше пробуется):
   ```json
   { "id": "my-new-method", "name": "Понятное название",
     "args": "--payload=tls_client_hello --lua-desync=fake:blob=fake_default_tls:tcp_md5:repeats=8 --lua-desync=multidisorder:pos=2,midsld" }
   ```
2. **Увеличьте `version`** на 1 (иначе программа не заметит изменений).
3. Закоммитьте в `master`. При следующем запуске у всех пользователей появится новый метод.

Разрешённые параметры в `args`: только `--payload=`, `--lua-desync=`, `--out-range=`, `--in-range=`
(без путей, кавычек и `@`). Блобы из `engine/files/fake` объявляются в `blobs`, свои Lua-файлы — в `lua_init`
и кладутся в `gui/data/lua/`. Программа отвергает файл целиком, если в нём что-то не так, — защита от подмены.

Синтаксис `--lua-desync` — в [документации zapret2](../docs/readme.md) и `lua/zapret-antidpi.lua`.
Проверить метод вручную удобно через ⚙ → «Для продвинутых» → «Использовать свою команду».

**3. Добавить сервис** — так же в `gui/data/services.json` (+1 к `version`). `checks.kind`: `http` — скачать
кусок страницы, `tls` — только защищённое подключение. Специальный адрес `youtube-video` — видеосервер YouTube,
который программа определяет сама.

**4. Обновить движок zapret2.** Раз в неделю workflow `lazeyka-sync.yml` подтягивает оригинал (или кнопка
«Sync fork» на GitHub). Новый релиз Лазейки: Actions → «Lazeyka» → Run workflow → указать версию.
Архив соберётся с последним релизом zapret2.

**5. Разобрать проблему.** Пользователь жмёт ⚙ → «Отчёт для помощи», присылает zip. Внутри: результаты
проверок по каждому адресу (на каком этапе рвётся), журнал winws2, итоговая командная строка.

## Сборка

```bash
dotnet publish gui/src/Lazeyka/Lazeyka.csproj -c Release -o out
```

Собирается и на Linux (`EnableWindowsTargeting`). Готовый архив с движком собирает
[.github/workflows/lazeyka.yml](../.github/workflows/lazeyka.yml).

## Лицензия

MIT. Движок zapret2 — © bol-van, MIT.
