# Сторонние компоненты FCreater v2.14

Лицензия FCreater относится к исходному коду самого приложения. Ниже указаны отдельные компоненты Windows-сборки.

| Компонент | Версия | Исходники и уведомления |
| --- | --- | --- |
| DjVuLibre (`libdjvulibre-21.dll`, `c44.exe`, `djvm.exe`) | MSYS2 UCRT64 3.5.30-1 | [Исходный пакет MSYS2](https://mirror.msys2.org/mingw/sources/mingw-w64-djvulibre-3.5.30-1.src.tar.zst), [GNU GPL](FCreater/licenses/DjVuLibre-COPYING.txt) |
| GCC runtime (`libgcc_s_seh-1.dll`, `libstdc++-6.dll`) | MSYS2 UCRT64 16.2.0-7 | [Исходный пакет MSYS2](https://mirror.msys2.org/mingw/sources/mingw-w64-gcc-16.2.0-7.src.tar.zst), [libgcc](FCreater/licenses/libgcc), [libstdc++](FCreater/licenses/libstdc++) |
| libjpeg-turbo | MSYS2 UCRT64 3.2.1-1 | [Исходный пакет MSYS2](https://repo.msys2.org/mingw/sources/mingw-w64-libjpeg-turbo-3.2.1-1.src.tar.zst), [уведомления](FCreater/licenses/libjpeg-turbo) |
| Winpthreads | MSYS2 UCRT64 14.0.0.r98.g19f5121a2-1 | [Исходный пакет MSYS2](https://repo.msys2.org/mingw/sources/mingw-w64-winpthreads-14.0.0.r98.g19f5121a2-1.src.tar.zst), [уведомления](FCreater/licenses/libwinpthread) |
| SkiaSharp | 3.119.2 | [Исходники](https://github.com/mono/SkiaSharp/tree/v3.119.2), [уведомления](FCreater/licenses/skiasharp.nativeassets.win32) |
| Сборки System.* | Версии указаны в метаданных DLL | [Исходники .NET CoreFX](https://github.com/dotnet/corefx), [уведомления](FCreater/licenses) |
| qpdf | 12.4.2 | [Исходники и выпуск qpdf](https://github.com/qpdf/qpdf/releases/tag/v12.4.2), [уведомления](FCreater/qpdf/NOTICE.md) |
| Inter | Шрифты из папки `fonts` | [Исходники](https://github.com/rsms/inter), [SIL Open Font License](FCreater/fonts/OFL.txt) |

Информация об оформлении приведена в [Artwork.txt](FCreater/licenses/Artwork.txt).

Исходные пакеты MSYS2 из таблицы собраны в `FCreater-v2.14-ThirdParty-Source.zip` для распространения рядом с Windows-архивом.
