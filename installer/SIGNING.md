# Подпись кода ASTRA

Сборки ASTRA пока выходят **без подписи издателя**: бесплатный доверенный сертификат нельзя получить
автоматически — его выдают только после проверки личности/проекта (SignPath Foundation, Azure Trusted
Signing, Certum и т. п.). Без сертификата Windows SmartScreen может показать предупреждение
«Неизвестный издатель». Целостность файлов всегда можно проверить по `SHA256SUMS.txt` в релизе.

## Бесплатная подпись для open-source (SignPath Foundation)

1. Подайте заявку на <https://signpath.org/apply.html> (программа для открытых проектов; решение
   принимает SignPath после проверки репозитория и процесса сборки).
2. После одобрения подключите SignPath к репозиторию `pes74099-svg/ASTRA`: создайте проект и политику
   подписи для `.exe` (ASTRA.exe и установщика).
3. Установите GitHub App SignPath и добавьте в workflow шаг подписи SignPath (или скачивание
   подписанных артефактов) вместо/после шага сборки. Готовый workflow `.github/workflows/release.yml`
   уже разделяет сборку, упаковку и публикацию, поэтому шаг подписи встраивается перед `Package zips`
   (для `ASTRA.exe`) и `Publish GitHub Release` (для установщика).

## Своя подпись через PFX в GitHub Actions

Если у вас есть сертификат code signing в формате `.pfx`, workflow подпишет `ASTRA.exe` в обеих
сборках и установщик автоматически. Добавьте секреты репозитория (`Settings → Secrets and variables →
Actions`):

| Секрет / переменная | Назначение |
|---|---|
| `SIGNING_PFX_BASE64` | содержимое `.pfx` в base64: `[Convert]::ToBase64String([IO.File]::ReadAllBytes('cert.pfx'))` |
| `SIGNING_PFX_PASSWORD` | пароль от `.pfx` |
| переменная `SIGNING_TIMESTAMP_URL` | необязательно; по умолчанию `http://timestamp.digicert.com` |

Если `SIGNING_PFX_BASE64` не задан, workflow просто собирает неподписанные файлы — ничего не ломается.

## Локальная подпись

```powershell
signtool sign /fd SHA256 /f cert.pfx /p "<пароль>" /tr http://timestamp.digicert.com /td SHA256 `
  stage\portable\ASTRA-1.2.3-win-x64-portable\ASTRA.exe `
  stage\lite\ASTRA-1.2.3-win-x64-lite\ASTRA.exe `
  dist\ASTRA-1.2.3-win-x64-setup.exe
```

Проверка: `signtool verify /pa /v dist\ASTRA-1.2.3-win-x64-setup.exe`.
