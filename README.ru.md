<a href="https://flute-cms.com">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/banner-dark.png">
    <img alt="flute-rust, плагин для Flute CMS" src=".github/banner-light.png">
  </picture>
</a>

<p align="center">
  Связывает сервер Rust (Oxide/uMod или Carbon) с сайтом на Flute CMS. Один файл, без зависимостей и открытых портов.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-blue"></a>
  <a href="https://umod.org"><img alt="Oxide/uMod" src="https://img.shields.io/badge/Oxide%2FuMod-2.0.7900-555"></a>
  <a href="https://carbonmod.gg"><img alt="Carbon" src="https://img.shields.io/badge/Carbon-2.0.264-555"></a>
</p>

<p align="center"><a href="README.md">English</a> · <b>Русский</b></p>

<p align="center">
  <img src=".github/demo.gif" width="720" alt="Привязка игрового аккаунта в профиле сайта на Flute CMS">
</p>

## Что умеет

- <img src=".github/icons/server-square.svg" width="18" height="18" align="top"> Передаёт сайту игроков в сети с их группами прав, карту, сид, размер мира, дату вайпа, FPS и очередь входа.
- <img src=".github/icons/programming.svg" width="18" height="18" align="top"> Исполняет команды сайта: консольные команды, кик, сообщения в чат, уведомления, группы прав, баны, блокировку чата. На каждую уходит ответ, дважды она не исполняется даже после перезапуска.
- <img src=".github/icons/bell.svg" width="18" height="18" align="top"> Сообщает о входах, выходах, смертях, вайпах и банах, выданных на сервере, и шлёт `player.stats`.
- <img src=".github/icons/link-round.svg" width="18" height="18" align="top"> `/link КОД` привязывает Steam-аккаунт к сайту, `/login` даёт одноразовую ссылку для входа, `/balance` показывает баланс на сайте.
- <img src=".github/icons/flag.svg" width="18" height="18" align="top"> `/report` отправляет жалобу на игрока с его последними сообщениями в чате.
- <img src=".github/icons/widget.svg" width="18" height="18" align="top"> `/flute` открывает меню сайта в игре.

## Что нужно на сайте

| Функция плагина | Модуль сайта | Цена |
|---|---|---|
| Привязка аккаунта, ссылка для входа, баланс, меню сайта, игроки онлайн | Ядро Flute | бесплатный |
| Баны и блокировки чата | [Sentinel](https://flute-cms.com) | платный |
| Статистика игроков | [Stats](https://flute-cms.com) | бесплатный |
| Жалобы на игроков | [Reports](https://flute-cms.com) | платный |
| Выдача групп и привилегий | [GiveCore](https://flute-cms.com) | бесплатный |
| События вайпа | [Wipes](https://flute-cms.com) | платный |

## Требования

- Oxide/uMod или Carbon. Плагин компилируется против Oxide 2.0.7900 и Carbon 2.0.264.
- По желанию: [Economics](https://umod.org/plugins/economics) или [Server Rewards](https://umod.org/plugins/server-rewards) для валюты сайта (`economy.*`).

## Установка

1. Скачайте `flute-rust-oxide-1.0.0.zip` из [Releases](https://github.com/Flute-CMS/flute-rust/releases) и положите `FluteRustConnect.cs` в `oxide/plugins/` (Oxide) или `carbon/plugins/` (Carbon).
2. На сайте: Админка → Серверы → ваш сервер → **GameLink** → скопируйте токен.
3. В консоли сервера:

   ```
   flute.setup https://your-site.example flute_srv_xxxxxxxx
   ```

4. Ответ `Connected to … (server #N)` значит, что связь есть. `flute.status` в любой момент покажет состояние.

Чтобы токена не было ни в файлах, ни в журнале консоли, задайте процессу сервера переменную `FLUTE_SERVER_TOKEN`.

## Настройки

`oxide/config/FluteRustConnect.json` (в Carbon `carbon/configs/`). Что меняют в первую очередь:

| Ключ | По умолчанию | Смысл |
|---|---|---|
| `Site URL` | | адрес сайта без косой черты в конце |
| `Server token` | | токен сервера из админки |
| `Allow raw console commands from the site` | `false` | выполнять консольные команды сайта; без них остаются только типовые действия |
| `Allow an http:// site URL` | `false` | разрешить адрес сайта с `http://` (только для сайта на этой же машине) |
| `Groups the site may never grant` | `["admin"]` | группы, которые сайт никогда не выдаёт |
| `Economy plugin by currency` | `Economics`, `ServerRewards` | какой плагин принимает `economy.*` для какой валюты |

Токен не покидает сервер: в каждом запросе id ключа и подпись, а из неподписанного ответа плагин ничего не выполняет. `flute.setup` работает только в консоли сервера.

Группы должны существовать до того, как сайт их выдаст: `oxide.group add vip` (Oxide) или `c.group add vip` (Carbon).

Все ключи, статистика игроков, жалобы и безопасность: [docs/connect](docs/connect/README.ru.md).

## Ссылки

[Flute CMS](https://flute-cms.com) · [Все плагины](https://github.com/Flute-CMS) · [Полная документация](docs/connect/README.ru.md) · Лицензия: [GPL-3.0](LICENSE)
