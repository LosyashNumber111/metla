"""Собирает Metla.app (macOS) и metla/ (Linux) из результатов dotnet publish и пакует их с правильными правами Unix.
На NTFS бит исполнения не хранится, поэтому права задаются прямо в архиве (zipfile external_attr, tarfile mode).

python pack.py <publish_root> <docs_dir> <version>
  publish_root/osx-arm64, osx-x64, linux-x64 — папки dotnet publish.
"""
import gzip, io, os, struct, sys, tarfile, zipfile
from PIL import Image

import macho

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
EPOCH = int(os.environ.get('SOURCE_DATE_EPOCH', '1767225600'))  # 2026-01-01: одинаковые даты — одинаковые архивы
ZIP_DATE = (2026, 1, 1, 0, 0, 0)

README_MAC = """Метла для macOS
================

Установка: перетащите Metla.app в папку «Программы».

Первый запуск. Метла не подписана сертификатом Apple, поэтому Gatekeeper предупредит:
  - щёлкните по Metla.app правой кнопкой (или с Control) → «Открыть» → «Открыть»;
  - macOS 15 и новее: попытайтесь открыть Metla.app, затем Системные настройки →
    Конфиденциальность и безопасность → «Всё равно открыть» и подтвердите;
  - если macOS пишет, что программа «повреждена», выполните в Терминале:
        xattr -dr com.apple.quarantine /Applications/Metla.app
    и запустите снова.
Если на Mac с Apple Silicon программа сразу закрывается, подпишите её локально:
        codesign --force --deep -s - /Applications/Metla.app

Что делает: очищает кэши и журналы программ, показывает, чем занят диск, ищет дубликаты,
большие и старые файлы, проверяет автозагрузку (LaunchAgents, LaunchDaemons, объекты входа)
и сетевые подключения. Удалённое попадает в Корзину; безвозвратно — только кэши и только если
вы включили это сами. Пункты, требующие прав администратора, выключены и спрашивают пароль.
Для полного доступа к кэшам Safari дайте Метле «Полный доступ к диску» в настройках
«Конфиденциальность и безопасность».

Сайт: https://metla-cleaners.web.app
Поддержать автора: https://dalink.to/dokkitheone


Metla for macOS
===============

Install: drag Metla.app to Applications.

First launch. Metla is not signed with an Apple certificate, so Gatekeeper will warn you:
  - right-click (or Control-click) Metla.app → Open → Open;
  - macOS 15+: try to open Metla.app once, then System Settings → Privacy & Security →
    Open Anyway, and confirm;
  - if macOS says the app is "damaged", run in Terminal:
        xattr -dr com.apple.quarantine /Applications/Metla.app
    and start it again.
If on Apple Silicon the app quits immediately, sign it locally:
        codesign --force --deep -s - /Applications/Metla.app

What it does: cleans app caches and logs, shows what takes disk space, finds duplicates and
large/old files, checks startup items (LaunchAgents, LaunchDaemons, login items) and network
connections. Removed items go to the Trash; permanent deletion applies to caches only and only
if you turn it on. Administrator items are off by default and ask for your password.
"""

README_LINUX = """Метла для Linux (x86-64)
========================

Установка для текущего пользователя (root не нужен):
    tar xzf Metla-Linux-x64.tar.gz
    cd metla && ./install.sh
Программа появится в меню приложений («Метла»). Удаление: ./uninstall.sh
Можно запускать и без установки: ./Metla

Нужны X11 или XWayland и fontconfig (есть в любом настольном дистрибутиве).
Пункты администратора (журнал systemd, кэш пакетов, snap, /var/log) выключены по умолчанию
и выполняются через pkexec — система спросит пароль.
Удалённое попадает в Корзину (~/.local/share/Trash); безвозвратно — только кэши, если вы включили это сами.
Настройки: ~/.config/metla

Сайт: https://metla-cleaners.web.app
Поддержать автора: https://dalink.to/dokkitheone


Metla for Linux (x86-64)
========================

Per-user install (no root needed):
    tar xzf Metla-Linux-x64.tar.gz
    cd metla && ./install.sh
Metla appears in the applications menu. Uninstall: ./uninstall.sh
You can also run it without installing: ./Metla

Requires X11 or XWayland and fontconfig (present on any desktop distribution).
Administrator items (systemd journal, package cache, snap, /var/log) are off by default and run
through pkexec, which asks for your password.
Removed items go to the Trash; permanent deletion applies to caches only and only if you enable it.
"""

INSTALL = """#!/bin/sh
# Устанавливает Метлу в ~/.local/share/metla и добавляет её в меню приложений.
set -e
SRC="$(cd "$(dirname "$0")" && pwd)"
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
DEST="$DATA/metla"
APPS="$DATA/applications"
mkdir -p "$DEST" "$APPS"
cp -f "$SRC/Metla" "$SRC/libSkiaSharp.so" "$SRC/libHarfBuzzSharp.so" "$SRC/icon.png" "$SRC/uninstall.sh" "$DEST/"
chmod 755 "$DEST/Metla" "$DEST/uninstall.sh"
sed "s|@DEST@|$DEST|g" "$SRC/metla.desktop" > "$APPS/metla.desktop"
chmod 644 "$APPS/metla.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APPS" >/dev/null 2>&1 || true
echo "Метла установлена: $DEST"
echo "Metla installed: $DEST"
"""

UNINSTALL = """#!/bin/sh
# Удаляет Метлу из ~/.local/share. Настройки (~/.config/metla) остаются — удалите их вручную, если нужно.
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
rm -f "$DATA/applications/metla.desktop"
rm -rf "$DATA/metla"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DATA/applications" >/dev/null 2>&1 || true
echo "Метла удалена. Настройки остались в ~/.config/metla"
echo "Metla removed. Settings are kept in ~/.config/metla"
"""

DESKTOP = """[Desktop Entry]
Type=Application
Name=Metla
Name[ru]=Метла
GenericName=Disk Cleaner
GenericName[ru]=Очистка диска
Comment=Clean caches, analyze disk usage, check startup items
Comment[ru]=Очистка кэшей, анализ диска, проверка автозагрузки
Exec=@DEST@/Metla
Icon=@DEST@/icon.png
Terminal=false
Categories=System;Utility;
StartupWMClass=Metla
"""


def info_plist(version):
    return f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key><string>ru</string>
  <key>CFBundleDisplayName</key><string>Метла</string>
  <key>CFBundleName</key><string>Metla</string>
  <key>CFBundleExecutable</key><string>Metla</string>
  <key>CFBundleIdentifier</key><string>com.metla.cleaner</string>
  <key>CFBundleIconFile</key><string>metla.icns</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>{version}</string>
  <key>CFBundleVersion</key><string>{version}</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key><string>Метла читает список объектов входа через System Events. Metla reads login items via System Events.</string>
  <key>NSDesktopFolderUsageDescription</key><string>Метла ищет на Рабочем столе дубликаты и большие файлы. Metla looks for duplicates and large files on the Desktop.</string>
  <key>NSDocumentsFolderUsageDescription</key><string>Метла ищет в Документах дубликаты и большие файлы. Metla looks for duplicates and large files in Documents.</string>
  <key>NSDownloadsFolderUsageDescription</key><string>Метла ищет в Загрузках дубликаты и большие файлы. Metla looks for duplicates and large files in Downloads.</string>
  <key>NSRemovableVolumesUsageDescription</key><string>Метла показывает, чем занят выбранный съёмный диск. Metla shows what takes space on the removable drive you chose.</string>
  <key>NSNetworkVolumesUsageDescription</key><string>Метла показывает, чем занят выбранный сетевой диск. Metla shows what takes space on the network drive you chose.</string>
</dict>
</plist>
"""


def icns(png_path):
    """ICNS из PNG: записи icp4/icp5/icp6/ic07/ic08 с PNG внутри (поддерживается с macOS 10.7)."""
    src = Image.open(png_path).convert('RGBA')
    out = b''
    for kind, size in (('icp4', 16), ('icp5', 32), ('icp6', 64), ('ic07', 128), ('ic08', 256)):
        buf = io.BytesIO()
        src.resize((size, size), Image.LANCZOS).save(buf, 'PNG', optimize=True)
        data = buf.getvalue()
        out += kind.encode() + struct.pack('>I', len(data) + 8) + data
    return b'icns' + struct.pack('>I', len(out) + 8) + out


def files_of(d):
    return sorted(f for f in os.listdir(d) if os.path.isfile(os.path.join(d, f)) and not f.endswith('.pdb') and not f.endswith('.dbg'))


def make_zip(path, entries):
    """entries: [(name, bytes|None, mode)] — None означает папку."""
    with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name, data, mode in entries:
            zi = zipfile.ZipInfo(name + ('/' if data is None else ''), ZIP_DATE)
            zi.create_system = 3  # Unix: Архиватор macOS и unzip берут права из external_attr
            if data is None:
                zi.external_attr = ((0o040000 | mode) << 16) | 0x10
                z.writestr(zi, b'')
            else:
                zi.external_attr = (0o100000 | mode) << 16
                zi.compress_type = zipfile.ZIP_DEFLATED
                z.writestr(zi, data, compresslevel=9)


def make_targz(path, entries):
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode='w', format=tarfile.PAX_FORMAT) as t:
        for name, data, mode in entries:
            ti = tarfile.TarInfo(name)
            ti.mtime, ti.uid, ti.gid, ti.uname, ti.gname = EPOCH, 0, 0, '', ''
            ti.mode = mode
            if data is None:
                ti.type = tarfile.DIRTYPE
                t.addfile(ti)
            else:
                ti.size = len(data)
                t.addfile(ti, io.BytesIO(data))
    with open(path, 'wb') as f, gzip.GzipFile(filename='', mode='wb', fileobj=f, compresslevel=9, mtime=0) as g:
        g.write(raw.getvalue())


def read(p):
    with open(p, 'rb') as f:
        return f.read()


def thin(data, cpu):
    """Из универсальной библиотеки (x64+arm64) оставляет нужную архитектуру; подпись внутри среза сохраняется."""
    if struct.unpack_from('>I', data, 0)[0] != macho.FAT_MAGIC:
        return data
    for i in range(struct.unpack_from('>I', data, 4)[0]):
        c, _, off, size, _ = struct.unpack_from('>iiIII', data, 8 + 20 * i)
        if c == cpu:
            return data[off:off + size]
    raise ValueError('architecture not found')


def mac(pub, out_zip, version, sign):
    exe = os.path.join(pub, 'Metla')
    if sign:
        macho.sign(exe, 'com.metla.cleaner')  # arm64: без подписи ядро macOS не запустит программу
        assert macho.verify(exe), 'signature check failed'
    entries = [('Metla.app', None, 0o755), ('Metla.app/Contents', None, 0o755), ('Metla.app/Contents/MacOS', None, 0o755),
               ('Metla.app/Contents/Resources', None, 0o755),
               ('Metla.app/Contents/Info.plist', info_plist(version).encode(), 0o644),
               ('Metla.app/Contents/PkgInfo', b'APPL????', 0o644),
               ('Metla.app/Contents/Resources/metla.icns', icns(os.path.join(ROOT, 'Assets', 'icon.png')), 0o644)]
    cpu = macho.CPU_ARM64 if sign else 0x01000007
    for f in files_of(pub):
        data = read(os.path.join(pub, f))
        if f.endswith('.dylib'): data = thin(data, cpu)
        entries.append((f'Metla.app/Contents/MacOS/{f}', data, 0o755 if f == 'Metla' or f.endswith('.dylib') else 0o644))
    entries.append(('README.txt', README_MAC.encode(), 0o644))
    make_zip(out_zip, entries)


def linux(pub, out_tgz):
    entries = [('metla', None, 0o755)]
    for f in files_of(pub):
        entries.append((f'metla/{f}', read(os.path.join(pub, f)), 0o755 if f == 'Metla' or f.endswith('.so') else 0o644))
    entries += [('metla/icon.png', read(os.path.join(ROOT, 'Assets', 'icon.png')), 0o644),
                ('metla/metla.desktop', DESKTOP.encode(), 0o644),
                ('metla/install.sh', INSTALL.encode(), 0o755),
                ('metla/uninstall.sh', UNINSTALL.encode(), 0o755),
                ('metla/README.txt', README_LINUX.encode(), 0o644)]
    make_targz(out_tgz, entries)


def inspect(path):
    """Печатает список файлов и права — проверка, что бит исполнения действительно записан в архив."""
    print(f'\n{os.path.basename(path)}: {os.path.getsize(path):,} bytes')
    bad = []
    if path.endswith('.zip'):
        with zipfile.ZipFile(path) as z:
            assert z.testzip() is None
            for i in z.infolist():
                mode = i.external_attr >> 16
                print(f'  {oct(mode & 0o777)} {i.file_size:>10}  {i.filename}')
                if i.filename.endswith('MacOS/Metla') and mode & 0o111 != 0o111: bad.append(i.filename)
    else:
        with tarfile.open(path) as t:
            for m in t.getmembers():
                print(f'  {oct(m.mode)} {m.size:>10}  {m.name}')
                if m.name in ('metla/Metla', 'metla/install.sh', 'metla/uninstall.sh') and m.mode != 0o755: bad.append(m.name)
    assert not bad, f'not executable: {bad}'


if __name__ == '__main__':
    pub_root, docs, version = sys.argv[1], sys.argv[2], sys.argv[3]
    outs = [os.path.join(docs, n) for n in ('Metla-macOS-arm64.zip', 'Metla-macOS-x64.zip', 'Metla-Linux-x64.tar.gz')]
    mac(os.path.join(pub_root, 'osx-arm64'), outs[0], version, sign=True)
    mac(os.path.join(pub_root, 'osx-x64'), outs[1], version, sign=False)
    linux(os.path.join(pub_root, 'linux-x64'), outs[2])
    for o in outs: inspect(o)
    # подписи библиотек после «прореживания» должны остаться верными
    with zipfile.ZipFile(outs[0]) as z, zipfile.ZipFile(outs[1]) as z2:
        for zz in (z, z2):
            for n in zz.namelist():
                if n.endswith('.dylib') or n.endswith('MacOS/Metla'):
                    tmp = os.path.join(HERE, '_check.bin')
                    open(tmp, 'wb').write(zz.read(n))
                    print(n, end=': '); ok = macho.verify(tmp); os.remove(tmp)
                    assert ok or n.endswith('MacOS/Metla'), n
