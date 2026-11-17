# -*- coding: utf-8 -*-
"""
Smart Cleaner — умная и безопасная очистка дисков Windows.

Вкладки:
  • Очистка      — кэши и временные файлы (только то, что программы пересоздают сами)
  • Анализ диска — что занимает место на любом диске/папке + умные рекомендации
  • Дубликаты    — поиск одинаковых файлов по содержимому (хэш)
  • Программы    — какие программы давно не запускались + удаление через их деинсталлятор
  • Инструменты  — гибернация, DISM, права администратора и т.п.

Защита: системные папки (Windows, Program Files, ProgramData), корни дисков,
служебные файлы (pagefile/hiberfil) удалить из программы невозможно.
Личные файлы удаляются только вручную, по вашему выбору и после подтверждения.
"""
import ctypes
import glob
import hashlib
import heapq
import math
import os
import queue
import shutil
import stat
import string
import subprocess
import sys
import threading
import time
from ctypes import wintypes

import tkinter as tk
from tkinter import ttk, messagebox, filedialog

APP_NAME = "Smart Cleaner"
APP_VER = "1.2"

# ───────────────────────────── окружение ─────────────────────────────
ENV = os.environ.get
U = ENV("USERPROFILE", "")
L = ENV("LOCALAPPDATA", "")
R = ENV("APPDATA", "")
WIN = ENV("WINDIR", r"C:\Windows")
PD = ENV("PROGRAMDATA", r"C:\ProgramData")
PF = ENV("ProgramFiles", r"C:\Program Files")
PF86 = ENV("ProgramFiles(x86)", r"C:\Program Files (x86)")
REPARSE = stat.FILE_ATTRIBUTE_REPARSE_POINT
HOUR = 3600


def j(*p):
    return os.path.join(*p)


def nc(p):
    return os.path.normcase(os.path.abspath(p))


# ───────────────────────────── категории очистки ─────────────────────────────
# group, id, name, desc, paths(glob), on (по умолчанию), admin, age (часы)
def _browser(group, cid, name, base_glob):
    return dict(group=group, id=cid, name=name, desc="Кэш страниц, кода и GPU — пересоздаётся",
                paths=[j(base_glob, "Cache"), j(base_glob, "Code Cache"), j(base_glob, "GPUCache"),
                       j(base_glob, "Service Worker", "CacheStorage")],
                on=True, admin=False, age=1)


CATEGORIES = [
    # ── Система
    dict(group="Система Windows", id="utemp", name="Временные файлы пользователя",
         desc="%TEMP% — остатки установщиков и программ (файлы старше 24 ч)",
         paths=[j(L, "Temp")], on=True, admin=False, age=24),
    dict(group="Система Windows", id="wtemp", name="Временные файлы Windows",
         desc="C:\\Windows\\Temp (нужны права администратора)",
         paths=[j(WIN, "Temp")], on=True, admin=True, age=24),
    dict(group="Система Windows", id="wupd", name="Скачанные обновления Windows",
         desc="Уже установленные пакеты обновлений (админ)",
         paths=[j(WIN, "SoftwareDistribution", "Download")], on=True, admin=True, age=24),
    dict(group="Система Windows", id="dlopt", name="Кэш оптимизации доставки",
         desc="Кэш раздачи обновлений между ПК (админ)",
         paths=[j(WIN, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows",
                  "DeliveryOptimization", "Cache")], on=True, admin=True, age=1),
    dict(group="Система Windows", id="wer", name="Отчёты об ошибках",
         desc="Windows Error Reporting — отчёты о сбоях",
         paths=[j(PD, "Microsoft", "Windows", "WER", "ReportArchive"),
                j(PD, "Microsoft", "Windows", "WER", "ReportQueue"),
                j(L, "Microsoft", "Windows", "WER")], on=True, admin=False, age=1),
    dict(group="Система Windows", id="dumps", name="Дампы падений программ",
         desc="Файлы .dmp после вылетов",
         paths=[j(L, "CrashDumps"), j(WIN, "Minidump")], on=True, admin=False, age=1),
    dict(group="Система Windows", id="thumbs", name="Кэш эскизов проводника",
         desc="Миниатюры картинок — пересоздаются",
         paths=[j(L, "Microsoft", "Windows", "Explorer", "thumbcache_*.db"),
                j(L, "Microsoft", "Windows", "Explorer", "iconcache_*.db")], on=True, admin=False, age=1),
    dict(group="Система Windows", id="inet", name="Кэш Internet Explorer / WinINet",
         desc="Старый системный веб-кэш",
         paths=[j(L, "Microsoft", "Windows", "INetCache")], on=True, admin=False, age=1),
    dict(group="Корзина", id="recycle", name="Корзина (все диски)",
         desc="Файлы, которые вы раньше удалили в корзину — удалятся безвозвратно", paths=[], on=False, admin=False, age=0),

    # ── Браузеры
    _browser("Браузеры", "chrome", "Google Chrome", j(L, "Google", "Chrome", "User Data", "*")),
    _browser("Браузеры", "edge", "Microsoft Edge", j(L, "Microsoft", "Edge", "User Data", "*")),
    _browser("Браузеры", "yandex", "Яндекс Браузер", j(L, "Yandex", "YandexBrowser", "User Data", "*")),
    _browser("Браузеры", "brave", "Brave", j(L, "BraveSoftware", "Brave-Browser", "User Data", "*")),
    _browser("Браузеры", "opera", "Opera / Opera GX", j(L, "Opera Software", "*")),
    dict(group="Браузеры", id="firefox", name="Mozilla Firefox", desc="Кэш страниц — пересоздаётся",
         paths=[j(L, "Mozilla", "Firefox", "Profiles", "*", "cache2")], on=True, admin=False, age=1),

    # ── Игры и видеокарта
    dict(group="Игры и видеокарта", id="nvidia", name="Кэш шейдеров NVIDIA",
         desc="Пересоздаётся при запуске игр (первый запуск чуть дольше)",
         paths=[j(L, "NVIDIA", "DXCache"), j(L, "NVIDIA", "GLCache"), j(L, "NVIDIA Corporation", "NV_Cache")],
         on=True, admin=False, age=1),
    dict(group="Игры и видеокарта", id="amd", name="Кэш шейдеров AMD",
         desc="Пересоздаётся при запуске игр",
         paths=[j(L, "AMD", "DxCache"), j(L, "AMD", "GLCache"), j(L, "AMD", "DxcCache")],
         on=True, admin=False, age=1),
    dict(group="Игры и видеокарта", id="d3d", name="Кэш шейдеров DirectX",
         desc="D3DSCache", paths=[j(L, "D3DSCache")], on=True, admin=False, age=1),
    dict(group="Игры и видеокарта", id="steam", name="Steam: веб-кэш и шейдеры",
         desc="htmlcache и shadercache — пересоздаются",
         paths=[j(L, "Steam", "htmlcache"), j(PF86, "Steam", "steamapps", "shadercache")],
         on=True, admin=False, age=1),
    dict(group="Игры и видеокарта", id="epic", name="Epic Games / Fortnite: логи и веб-кэш",
         desc="Логи и кэш лаунчера",
         paths=[j(L, "EpicGamesLauncher", "Saved", "webcache*"), j(L, "EpicGamesLauncher", "Saved", "Logs"),
                j(L, "FortniteGame", "Saved", "Logs")], on=True, admin=False, age=1),
    dict(group="Игры и видеокарта", id="roblox", name="Roblox: логи",
         desc="Логи клиента", paths=[j(L, "Roblox", "logs")], on=True, admin=False, age=1),
    dict(group="Игры и видеокарта", id="prism", name="Minecraft (PrismLauncher): кэш, логи, краши",
         desc="Миры, моды и сохранения НЕ трогаются",
         paths=[j(R, "PrismLauncher", "cache"), j(R, "PrismLauncher", "logs"),
                j(R, "PrismLauncher", "instances", "*", "minecraft", "logs"),
                j(R, "PrismLauncher", "instances", "*", ".minecraft", "logs"),
                j(R, "PrismLauncher", "instances", "*", "minecraft", "crash-reports"),
                j(R, "PrismLauncher", "instances", "*", ".minecraft", "crash-reports"),
                j(R, ".minecraft", "logs"), j(R, ".minecraft", "crash-reports")],
         on=True, admin=False, age=1),

    # ── Приложения
    dict(group="Приложения", id="discord", name="Discord: кэш",
         desc="Картинки и код — пересоздаются",
         paths=[j(R, "discord", "Cache"), j(R, "discord", "Code Cache"), j(R, "discord", "GPUCache")],
         on=True, admin=False, age=1),
    dict(group="Приложения", id="vscode", name="VS Code: кэш",
         desc="Кэш редактора",
         paths=[j(R, "Code", "Cache"), j(R, "Code", "CachedData"), j(R, "Code", "Code Cache"),
                j(R, "Code", "CachedExtensionVSIXs")], on=True, admin=False, age=1),
    dict(group="Приложения", id="teams", name="Microsoft Teams: кэш",
         desc="Кэш клиента", paths=[j(R, "Microsoft", "Teams", "Cache"), j(R, "Microsoft", "Teams", "Code Cache")],
         on=True, admin=False, age=1),
    dict(group="Приложения", id="telegram", name="Telegram: кэш медиа (закройте Telegram!)",
         desc="Просмотренные фото/видео скачаются заново. Переписка не удаляется",
         paths=[j(R, "Telegram Desktop", "tdata", "user_data")], on=False, admin=False, age=1),

    # ── Разработка
    dict(group="Разработка", id="pip", name="Кэш pip (Python)",
         desc="Скачанные пакеты — скачаются снова при необходимости",
         paths=[j(L, "pip", "cache")], on=True, admin=False, age=1),
    dict(group="Разработка", id="npm", name="Кэш npm / yarn",
         desc="Скачанные JS-пакеты",
         paths=[j(L, "npm-cache"), j(R, "npm-cache"), j(L, "Yarn", "Cache")], on=True, admin=False, age=1),
    dict(group="Разработка", id="gradle", name="Кэш Gradle",
         desc="Скачается снова при следующей сборке проекта",
         paths=[j(U, ".gradle", "caches")], on=False, admin=False, age=1),
    dict(group="Разработка", id="nuget", name="Кэш NuGet",
         desc="Пакеты .NET — скачаются снова при сборке",
         paths=[j(U, ".nuget", "packages")], on=False, admin=False, age=1),
]

CLEAN_ROOTS = [nc(p) for p in (L, R, U, WIN, PD, j(PF86, "Steam")) if p]
CLEAN_FORBIDDEN = [nc(p) for p in (
    j(WIN, "System32"), j(WIN, "SysWOW64"), j(WIN, "WinSxS"),
    j(U, "Documents"), j(U, "Desktop"), j(U, "Pictures"), j(U, "Videos"),
    j(U, "Music"), j(U, "Downloads"))]

# Деревья, из которых нельзя удалять вручную (анализ/дубликаты)
PROTECTED_TREES = [nc(p) for p in (WIN, PF, PF86, PD) if p]


def _shell_folder(csidl):
    try:
        buf = ctypes.create_unicode_buffer(260)
        if ctypes.windll.shell32.SHGetFolderPathW(None, csidl, None, 0, buf) == 0:
            return buf.value
    except Exception:
        pass
    return ""


SYS_DRIVE = os.path.splitdrive(WIN)[0] + os.sep
PROTECTED_EXACT = {nc(p) for p in (
    U, L, R, j(U, "AppData"), j(U, "AppData", "LocalLow"), j(U, "Desktop"), j(U, "Documents"),
    j(U, "Downloads"), j(U, "Pictures"), j(U, "Videos"), j(U, "Music"), j(U, "Saved Games"),
    j(U, ".minecraft"), j(R, ".minecraft"), j(R, "PrismLauncher", "instances"), j(R, "ModrinthApp", "profiles"),
    j(SYS_DRIVE, "Users"), j(SYS_DRIVE, "Users", "Public"), ENV("OneDrive", ""),
    _shell_folder(0x0010), _shell_folder(0x0005), _shell_folder(0x0027), _shell_folder(0x000E)) if p}
PROTECTED_NAMES = {"$recycle.bin", "system volume information", "pagefile.sys", "hiberfil.sys",
                   "swapfile.sys", "dumpstack.log.tmp", "bootmgr", "boot", "recovery", "efi"}


def under(p, roots):
    return any(p == r or p.startswith(r + os.sep) for r in roots)


def is_protected(path):
    p = nc(path)
    if len(p) <= 3:  # корень диска
        return True
    if p in PROTECTED_EXACT or under(p, PROTECTED_TREES):
        return True
    # папка, внутри которой лежит что-то защищённое (например C:\Users или профиль целиком)
    if any(e.startswith(p + os.sep) for e in PROTECTED_EXACT):
        return True
    parts = p.split(os.sep)
    if len(parts) == 2 and parts[1] in PROTECTED_NAMES:
        return True
    if os.path.basename(p) in ("pagefile.sys", "hiberfil.sys", "swapfile.sys"):
        return True
    if getattr(sys, "frozen", False) and p == nc(sys.executable):
        return True
    return False


def clean_path_allowed(path):
    p = nc(path)
    return under(p, CLEAN_ROOTS) and not under(p, CLEAN_FORBIDDEN) and p not in {nc(x) for x in CLEAN_ROOTS}


# ───────────────────────────── утилиты ─────────────────────────────
def safe_date(t):
    try:
        return time.strftime("%d.%m.%Y", time.localtime(t)) if t else ""
    except (OSError, OverflowError, ValueError):
        return ""


def human(n):
    n = float(n)
    for unit in ("Б", "КБ", "МБ", "ГБ", "ТБ"):
        if abs(n) < 1024 or unit == "ТБ":
            return f"{int(n)} {unit}" if unit == "Б" else f"{n:.1f} {unit}"
        n /= 1024


def bar(frac, width=14):
    frac = max(0.0, min(1.0, frac))
    full = int(round(frac * width))
    return "█" * full + "░" * (width - full) + f" {frac * 100:5.1f}%"


def is_admin():
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        return False


def relaunch_as_admin():
    if getattr(sys, "frozen", False):
        exe, params = sys.executable, ""
    else:
        exe, params = sys.executable, f'"{os.path.abspath(__file__)}"'
    r = ctypes.windll.shell32.ShellExecuteW(None, "runas", exe, params, None, 1)
    return r > 32


def run_elevated_console(command):
    """Открывает консоль с правами администратора и выполняет команду (видно ход работы)."""
    if is_admin():
        subprocess.Popen(["cmd.exe", "/k", command], creationflags=subprocess.CREATE_NEW_CONSOLE)
        return True
    r = ctypes.windll.shell32.ShellExecuteW(None, "runas", "cmd.exe", f"/k {command}", None, 1)
    return r > 32


def list_drives():
    res = []
    k32 = ctypes.windll.kernel32
    mask = k32.GetLogicalDrives()
    for i, ch in enumerate(string.ascii_uppercase):
        if not (mask >> i) & 1:
            continue
        root = f"{ch}:\\"
        dtype = k32.GetDriveTypeW(root)
        if dtype not in (2, 3):  # съёмный / локальный
            continue
        try:
            u = shutil.disk_usage(root)
        except OSError:
            continue
        buf = ctypes.create_unicode_buffer(261)
        k32.GetVolumeInformationW(root, buf, 261, None, None, None, None, 0)
        res.append(dict(root=root, label=buf.value or ("Съёмный диск" if dtype == 2 else "Локальный диск"),
                        total=u.total, used=u.used, free=u.free, removable=dtype == 2))
    return res


def open_in_explorer(path):
    if os.path.exists(path):
        subprocess.Popen(f'explorer /select,"{path}"')
    elif os.path.exists(os.path.dirname(path)):
        os.startfile(os.path.dirname(path))


class SHFILEOPSTRUCTW(ctypes.Structure):
    _fields_ = [("hwnd", wintypes.HWND), ("wFunc", ctypes.c_uint), ("pFrom", wintypes.LPCWSTR),
                ("pTo", wintypes.LPCWSTR), ("fFlags", ctypes.c_ushort), ("fAnyOperationsAborted", wintypes.BOOL),
                ("hNameMappings", ctypes.c_void_p), ("lpszProgressTitle", wintypes.LPCWSTR)]


def send_to_recycle(paths):
    """Перемещает в корзину. Возвращает True при успехе."""
    if not paths:
        return True
    op = SHFILEOPSTRUCTW()
    op.wFunc = 3  # FO_DELETE
    op.pFrom = "\0".join(os.path.abspath(p) for p in paths) + "\0"
    # ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI | WANTNUKEWARNING
    op.fFlags = 0x40 | 0x10 | 0x04 | 0x400 | 0x4000
    return ctypes.windll.shell32.SHFileOperationW(ctypes.byref(op)) == 0 and not op.fAnyOperationsAborted


def delete_forever(path):
    def onerr(func, p, _exc):
        try:
            os.chmod(p, stat.S_IWRITE)
            func(p)
        except OSError:
            pass
    if os.path.isdir(path) and not os.path.islink(path):
        shutil.rmtree(path, onerror=onerr)
    else:
        try:
            os.chmod(path, stat.S_IWRITE)
        except OSError:
            pass
        os.remove(path)


class SHQUERYRBINFO(ctypes.Structure):
    _fields_ = [("cbSize", wintypes.DWORD), ("i64Size", ctypes.c_longlong), ("i64NumItems", ctypes.c_longlong)]


def recycle_info():
    info = SHQUERYRBINFO()
    info.cbSize = ctypes.sizeof(info)
    if ctypes.windll.shell32.SHQueryRecycleBinW(None, ctypes.byref(info)) == 0:
        return info.i64Size, info.i64NumItems
    return 0, 0


def empty_recycle():
    ctypes.windll.shell32.SHEmptyRecycleBinW(None, None, 0x1 | 0x2 | 0x4)


def walk_files(root, cancel=None):
    """(путь, stat) всех файлов внутри root; ссылки и junction не открываются."""
    try:
        st = os.lstat(root)
    except OSError:
        return
    if not stat.S_ISDIR(st.st_mode):
        yield root, st
        return
    if st.st_file_attributes & REPARSE:
        return
    stack = [root]
    while stack:
        if cancel is not None and cancel.is_set():
            return
        d = stack.pop()
        try:
            it = os.scandir(d)
        except OSError:
            continue
        with it:
            for e in it:
                try:
                    est = e.stat(follow_symlinks=False)
                except OSError:
                    continue
                if stat.S_ISDIR(est.st_mode):
                    if not est.st_file_attributes & REPARSE:
                        stack.append(e.path)
                elif not est.st_file_attributes & REPARSE:
                    yield e.path, est


def prune_empty_dirs(root, min_age=0):
    now = time.time()

    def _prune(d, is_root):
        try:
            with os.scandir(d) as it:
                for e in it:
                    try:
                        if e.is_dir(follow_symlinks=False) and not e.stat(follow_symlinks=False).st_file_attributes & REPARSE:
                            _prune(e.path, False)
                    except OSError:
                        pass
        except OSError:
            return
        if not is_root:
            try:
                if now - os.stat(d).st_mtime >= min_age:
                    os.rmdir(d)
            except OSError:
                pass
    if os.path.isdir(root):
        _prune(root, True)


def category_paths(cat):
    out = []
    for pat in cat["paths"]:
        for p in (glob.glob(pat) if any(c in pat for c in "*?[") else [pat]):
            if os.path.exists(p) and clean_path_allowed(p):
                out.append(p)
    return out


def process_category(cat, delete, cancel=None):
    """Возвращает (найдено_байт, файлов, удалено_байт)."""
    if cat["id"] == "recycle":
        size, items = recycle_info()
        if delete and items:
            empty_recycle()
            return size, items, size - recycle_info()[0]
        return size, items, 0
    now = time.time()
    min_age = cat["age"] * HOUR
    found = files = removed = 0
    for root in category_paths(cat):
        for fp, st in walk_files(root, cancel):
            if now - st.st_mtime < min_age:
                continue
            found += st.st_size
            files += 1
            if delete:
                try:
                    if st.st_file_attributes & stat.FILE_ATTRIBUTE_READONLY:
                        os.chmod(fp, stat.S_IWRITE)
                    os.remove(fp)
                    removed += st.st_size
                except OSError:
                    pass  # файл занят — пропускаем
        if delete:
            prune_empty_dirs(root, min_age)
    return found, files, removed


# ───────────────────────────── анализ диска ─────────────────────────────
JUNK_DIRS = {"node_modules": "Папки node_modules (восстановит npm install)",
             "__pycache__": "Кэш Python (__pycache__)",
             ".pytest_cache": "Кэш pytest", ".mypy_cache": "Кэш mypy", ".next": "Сборки Next.js (.next)",
             "windows.old": "Старая версия Windows (Windows.old) — удаляйте через «Очистку диска»",
             "$windows.~bt": "Остатки обновления Windows ($Windows.~BT)"}
TEMP_EXT = {".tmp", ".temp", ".dmp", ".chk", ".~tmp", ".crdownload"}
JUNK_SKIP_ROOTS = [nc(p) for p in (j(R, "npm"), j(L, "Programs"), PF, PF86, PD) if p]
INSTALLER_EXT = {".exe", ".msi", ".iso", ".zip", ".rar", ".7z", ".img", ".apk"}
VIDEO_EXT = {".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts"}


class Node:
    __slots__ = ("name", "path", "size", "own", "files", "children", "parent", "prot", "junk", "dl")

    def __init__(self, name, path, parent=None):
        self.name, self.path, self.parent = name, path, parent
        self.size = self.own = self.files = 0
        self.children = []
        self.prot = parent.prot if parent else False
        self.junk = parent.junk if parent else False
        self.dl = parent.dl if parent else False
        if not self.prot and nc(path) in PROTECTED_TREES:
            self.prot = True


class TopN:
    def __init__(self, n):
        self.n, self.h = n, []

    def add(self, size, item):
        if len(self.h) < self.n:
            heapq.heappush(self.h, (size, item))
        elif size > self.h[0][0]:
            heapq.heapreplace(self.h, (size, item))

    def sorted(self):
        return sorted(self.h, reverse=True)


def analyze(root, cancel, progress):
    rootnode = Node(root, root)
    nodes = [rootnode]
    stack = [rootnode]
    big = TopN(300)
    types = {}
    rec = {"junkdirs": [], "temp": TopN(400), "logs": TopN(300), "inst": TopN(300), "video": TopN(200)}
    rec_tot = {"temp": 0, "logs": 0, "inst": 0, "video": 0}
    now = time.time()
    count = 0
    last = time.time()
    while stack:
        if cancel.is_set():
            break
        node = stack.pop()
        try:
            it = os.scandir(node.path)
        except OSError:
            continue
        with it:
            for e in it:
                try:
                    st = e.stat(follow_symlinks=False)
                except OSError:
                    continue
                if st.st_file_attributes & REPARSE:
                    continue
                if stat.S_ISDIR(st.st_mode):
                    child = Node(e.name, e.path, node)
                    low = e.name.lower()
                    if low in ("downloads", "загрузки"):
                        child.dl = True
                    if low in JUNK_DIRS and not child.junk and not child.prot and \
                            not under(nc(e.path), JUNK_SKIP_ROOTS) and \
                            (low != "node_modules" or os.path.exists(j(node.path, "package.json"))):
                        child.junk = True
                        rec["junkdirs"].append((low, child))
                    node.children.append(child)
                    nodes.append(child)
                    stack.append(child)
                    continue
                size = st.st_size
                node.own += size
                node.files += 1
                count += 1
                ext = os.path.splitext(e.name)[1].lower()
                t = types.get(ext)
                if t is None:
                    types[ext] = [size, 1]
                else:
                    t[0] += size
                    t[1] += 1
                big.add(size, e.path)
                if not node.prot and not node.junk:
                    if ext in TEMP_EXT:
                        rec["temp"].add(size, e.path); rec_tot["temp"] += size
                    elif ext == ".log" and size > 10 * 2 ** 20:
                        rec["logs"].add(size, e.path); rec_tot["logs"] += size
                    elif node.dl and ext in INSTALLER_EXT and now - st.st_mtime > 30 * 86400:
                        rec["inst"].add(size, e.path); rec_tot["inst"] += size
                    elif ext in VIDEO_EXT and size > 500 * 2 ** 20:
                        rec["video"].add(size, e.path); rec_tot["video"] += size
                if time.time() - last > 0.15:
                    last = time.time()
                    progress(count, node.path)
    for n in nodes:
        n.size = n.own
    for n in reversed(nodes):
        if n.parent is not None:
            n.parent.size += n.size
            n.parent.files += n.files
    return dict(root=rootnode, big=big.sorted(), types=types, rec=rec, rec_tot=rec_tot, count=count)


# ───────────────────────────── дубликаты ─────────────────────────────
DUP_SKIP = [nc(p) for p in (WIN, PF, PF86, PD, L, R, j(U, "AppData"), j(U, "Saved Games"),
                            j(U, ".minecraft"), j(U, "OneDrive", ".849C9593-D756-4E56-8D6E-42412F2A707B")) if p]


def _hash(path, limit=None):
    h = hashlib.blake2b(digest_size=20)
    try:
        with open(path, "rb") as f:
            if limit:
                h.update(f.read(limit))
                try:
                    f.seek(-limit, os.SEEK_END)
                    h.update(f.read(limit))
                except OSError:
                    pass
            else:
                for chunk in iter(lambda: f.read(1 << 20), b""):
                    h.update(chunk)
    except OSError:
        return None
    return h.hexdigest()


def find_duplicates(root, min_size, cancel, progress):
    by_size = {}
    n = 0
    last = time.time()
    stack = [root]
    while stack:
        if cancel.is_set():
            return []
        d = stack.pop()
        try:
            it = os.scandir(d)
        except OSError:
            continue
        with it:
            for e in it:
                try:
                    st = e.stat(follow_symlinks=False)
                except OSError:
                    continue
                if st.st_file_attributes & REPARSE:
                    continue
                if stat.S_ISDIR(st.st_mode):
                    p = nc(e.path)
                    if not under(p, DUP_SKIP) and e.name.lower() not in PROTECTED_NAMES:
                        stack.append(e.path)
                elif st.st_size >= min_size:
                    by_size.setdefault(st.st_size, []).append((e.path, st.st_mtime))
                    n += 1
                    if time.time() - last > 0.15:
                        last = time.time()
                        progress(f"Сканирование: {n} файлов…  {d}")
    cands = [(s, lst) for s, lst in by_size.items() if len(lst) > 1]
    groups = []
    total = sum(len(l) for _, l in cands)
    done = 0
    for size, lst in sorted(cands, reverse=True):
        part = {}
        for path, mt in lst:
            if cancel.is_set():
                return groups
            done += 1
            if time.time() - last > 0.15:
                last = time.time()
                progress(f"Сравнение содержимого: {done}/{total}…")
            hp = _hash(path, 65536)
            if hp:
                part.setdefault(hp, []).append((path, mt))
        for plist in part.values():
            if len(plist) < 2:
                continue
            if size <= 2 * 65536:
                groups.append((size, plist))
                continue
            full = {}
            for path, mt in plist:
                if cancel.is_set():
                    return groups
                hf = _hash(path)
                if hf:
                    full.setdefault(hf, []).append((path, mt))
            for flist in full.values():
                if len(flist) > 1:
                    groups.append((size, flist))
    groups.sort(key=lambda g: g[0] * (len(g[1]) - 1), reverse=True)
    return groups


# ───────────────────────────── установленные программы ─────────────────────────────
PFW = ENV("ProgramW6432", PF)
KNOWN_FOLDERS = {
    "{6D809377-6AF0-444B-8957-A3773F02200E}": PFW,                 # ProgramFilesX64
    "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}": PF86,                # ProgramFilesX86
    "{905E63B6-C1BF-494E-B29C-65B732D3D21A}": PF,                  # ProgramFiles
    "{F38BF404-1D43-42F2-9305-67DE0B28FC23}": WIN,                 # Windows
    "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}": j(WIN, "System32"),  # System
    "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}": j(WIN, "SysWOW64"),  # SystemX86
    "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}": L,                   # LocalAppData
    "{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}": R,                   # RoamingAppData
    "{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}": PD,                  # ProgramData
    "{0762D272-C50A-4BB0-A382-697DCD729B80}": j(os.path.splitdrive(WIN)[0] + os.sep, "Users"),
    "{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}": j(R, "Microsoft", "Windows", "Start Menu", "Programs"),
    "{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}": j(PD, "Microsoft", "Windows", "Start Menu", "Programs"),
    "{9E3995AB-1F9C-4F13-B827-48B24B6C7174}": j(R, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned"),
    "{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}": j(U, "Desktop"),
    "{C4AA340D-F20F-4863-AFEF-F87EF2E6BA25}": j(os.path.splitdrive(WIN)[0] + os.sep, "Users", "Public", "Desktop"),
}
# Запуски этих exe не считаются «использованием» (обновлялки, службы, деинсталляторы)
NOT_USAGE_WORDS = ("unins", "uninst", "setup", "install", "update", "crash", "report", "service", "helper",
                   "elevat", "broker", "container", "telemetry", "agent", "notif", "bootstrap", "maintenance")
SYSTEM_PROG_RE = None  # компилируется лениво


def _is_usage_exe(path):
    b = os.path.basename(path).lower()
    return b.endswith(".exe") and not any(w in b for w in NOT_USAGE_WORDS)


def _filetime(ft):
    return ft / 1e7 - 11644473600 if ft else 0.0


def _abs_win_path(p):
    return len(p) > 3 and p[1] == ":" and p[2] == "\\"


def usage_bam():
    """Background Activity Moderator (последние ~7 дней): {путь_exe: время}."""
    import struct
    import winreg
    out = {}
    devmap = {}
    buf = ctypes.create_unicode_buffer(1024)
    for ch in string.ascii_uppercase:
        if ctypes.windll.kernel32.QueryDosDeviceW(f"{ch}:", buf, 1024):
            devmap[buf.value.lower()] = f"{ch}:"
    for sub in (r"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings",
                r"SYSTEM\CurrentControlSet\Services\bam\UserSettings"):
        try:
            root = winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, sub)
        except OSError:
            continue
        i = 0
        while True:
            try:
                sid = winreg.EnumKey(root, i)
            except OSError:
                break
            i += 1
            try:
                sk = winreg.OpenKey(root, sid)
            except OSError:
                continue
            k = 0
            while True:
                try:
                    name, data, _ = winreg.EnumValue(sk, k)
                except OSError:
                    break
                k += 1
                if not isinstance(data, bytes) or len(data) < 8 or not name.lower().startswith("\\device\\"):
                    continue
                low = name.lower()
                for dev, letter in devmap.items():
                    if low.startswith(dev + "\\"):
                        path = os.path.normcase(letter + name[len(dev):])
                        t = _filetime(struct.unpack_from("<Q", data, 0)[0])
                        out[path] = max(out.get(path, 0), t)
                        break
        break
    return out


def usage_prefetch():
    """Prefetch (нужны права администратора): {имя_exe: время последнего запуска}."""
    out = {}
    try:
        with os.scandir(j(WIN, "Prefetch")) as it:
            for e in it:
                if e.name.lower().endswith(".pf") and "-" in e.name:
                    exe = e.name.rsplit("-", 1)[0].lower()
                    try:
                        out[exe] = max(out.get(exe, 0), e.stat().st_mtime)
                    except OSError:
                        pass
    except OSError:
        pass
    return out


def last_access_enabled():
    import winreg
    try:
        k = winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"SYSTEM\CurrentControlSet\Control\FileSystem")
        v = winreg.QueryValueEx(k, "NtfsDisableLastAccessUpdate")[0]
        return (v & 1) == 0
    except OSError:
        return False


def _clean_exe_path(s):
    """Из строки вида '"C:\\x\\app.exe",0' или 'C:\\x\\app.exe /S' достаёт путь к exe."""
    if not s:
        return None
    s = os.path.expandvars(str(s).strip())
    if s.startswith('"'):
        end = s.find('"', 1)
        p = s[1:end] if end > 0 else s[1:]
    else:
        low = s.lower()
        idx = low.find(".exe")
        p = s[:idx + 4] if idx >= 0 else s.split(",")[0]
    p = p.split(",")[0].strip()
    return p if _abs_win_path(p) else None


BAD_PROG_DIRS = None


def _program_folder(loc, icon, unin):
    global BAD_PROG_DIRS
    if BAD_PROG_DIRS is None:
        BAD_PROG_DIRS = {nc(p) for p in (WIN, j(WIN, "System32"), j(WIN, "SysWOW64"), j(WIN, "Installer"),
                                          PF, PF86, PFW, PD, U, L, R, j(L, "Programs"),
                                          j(PF, "Common Files"), j(PF86, "Common Files"), j(PFW, "Common Files"),
                                          j(L, "Package Cache"), j(PD, "Microsoft", "Windows", "Start Menu")) if p}
    cands = []
    if loc:
        cands.append(os.path.expandvars(str(loc).strip().strip('"')))
    for s in (icon, unin):
        p = _clean_exe_path(s)
        if p and not os.path.basename(p).lower() in ("msiexec.exe", "rundll32.exe"):
            cands.append(os.path.dirname(p))
    for c in cands:
        if not c or not _abs_win_path(c.rstrip("\\") + "\\x"):
            continue
        n = nc(c)
        if len(n) <= 3 or n in BAD_PROG_DIRS or under(n, [nc(j(PD, "Package Cache")), nc(j(WIN, "Installer"))]):
            continue
        if os.path.isdir(c):
            return os.path.normpath(c)
    return None


def is_system_program(name, publisher):
    global SYSTEM_PROG_RE
    import re
    if SYSTEM_PROG_RE is None:
        SYSTEM_PROG_RE = re.compile(
            r"visual c\+\+|redistributable|redist|runtime|\.net |\.net$|net framework|directx|driver|драйвер|"
            r"\bsdk\b|webview2|update health|microsoft edge|windows (sdk|driver|app cert|software development)|"
            r"vcredist|physx|chipset|realtek|intel\(r\)|\bintel\b|amd software|radeon|nvidia (graphics|hd audio|"
            r"physx|frameview|usbc|install|update|app|geforce)|java\(tm\)|openjdk|\bjdk\b|\bjre\b|"
            r"microsoft (update|office click|gameinput|xna)|windows pc health|teams machine-wide|"
            r"vulkan|openal|xinput|ue4 prerequisites|epic online services|steamworks common|"
            r"python launcher|git credential", re.I)
    return bool(SYSTEM_PROG_RE.search(name)) or (publisher or "").lower().startswith(
        ("intel", "realtek", "advanced micro devices"))


def list_programs():
    """Установленные программы из реестра (как в «Программы и компоненты»)."""
    import winreg
    keys = [(winreg.HKEY_LOCAL_MACHINE, winreg.KEY_WOW64_64KEY, "все пользователи"),
            (winreg.HKEY_LOCAL_MACHINE, winreg.KEY_WOW64_32KEY, "все пользователи"),
            (winreg.HKEY_CURRENT_USER, 0, "текущий пользователь")]
    seen = set()
    res = []
    for hive, flag, scope in keys:
        try:
            root = winreg.OpenKey(hive, r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", 0,
                                  winreg.KEY_READ | flag)
        except OSError:
            continue
        i = 0
        while True:
            try:
                sub = winreg.EnumKey(root, i)
            except OSError:
                break
            i += 1
            try:
                sk = winreg.OpenKey(root, sub)
            except OSError:
                continue

            def v(n, sk=sk):
                try:
                    return winreg.QueryValueEx(sk, n)[0]
                except OSError:
                    return None
            name = v("DisplayName")
            unin = v("UninstallString")
            if not name or not unin:
                continue
            if v("SystemComponent") == 1 or v("ParentKeyName") or \
                    str(v("ReleaseType") or "").lower() in ("update", "hotfix", "security update", "service pack"):
                continue
            name = str(name).strip()
            ident = (name.lower(), str(v("DisplayVersion") or ""))
            if ident in seen:
                continue
            seen.add(ident)
            publisher = str(v("Publisher") or "").strip()
            size = v("EstimatedSize")
            try:
                size = int(size) * 1024 if size else 0
            except (TypeError, ValueError):
                size = 0
            idate = 0
            raw = str(v("InstallDate") or "")
            if len(raw) == 8 and raw.isdigit():
                try:
                    idate = time.mktime(time.strptime(raw, "%Y%m%d"))
                except (ValueError, OverflowError):
                    idate = 0
            folder = _program_folder(v("InstallLocation"), v("DisplayIcon"), unin)
            res.append(dict(regkey=sub, name=name, version=str(v("DisplayVersion") or ""), publisher=publisher,
                            uninstall=str(unin), folder=folder, size=size, size_est=bool(size),
                            installed=idate, scope=scope, system=is_system_program(name, publisher),
                            last=0.0, source=""))
    return res


def _program_exes(folder, max_depth=3, max_entries=4000):
    """exe-файлы в папке программы (с ограничением глубины): [(путь, stat)]."""
    out = []
    seen = 0
    stack = [(folder, 0)]
    while stack and seen < max_entries:
        d, depth = stack.pop()
        try:
            it = os.scandir(d)
        except OSError:
            continue
        with it:
            for e in it:
                seen += 1
                try:
                    st = e.stat(follow_symlinks=False)
                except OSError:
                    continue
                if st.st_file_attributes & REPARSE:
                    continue
                if stat.S_ISDIR(st.st_mode):
                    if depth < max_depth:
                        stack.append((e.path, depth + 1))
                elif e.name.lower().endswith(".exe"):
                    out.append((e.path, st))
    return out


def lnk_target(path):
    """Минимальный разбор .lnk: возвращает локальный путь цели или None."""
    import struct
    try:
        with open(path, "rb") as f:
            data = f.read(65536)
    except OSError:
        return None
    try:
        return _parse_lnk(data)
    except (struct.error, ValueError, IndexError):
        return None


def _parse_lnk(data):
    import struct
    if len(data) < 0x4E or struct.unpack_from("<I", data, 0)[0] != 0x4C:
        return None
    flags = struct.unpack_from("<I", data, 0x14)[0]
    pos = 0x4C
    if flags & 0x01:  # HasLinkTargetIDList
        pos += 2 + struct.unpack_from("<H", data, pos)[0]
    if not flags & 0x02 or pos + 0x20 > len(data):  # HasLinkInfo
        return None
    hdr = struct.unpack_from("<I", data, pos + 4)[0]
    li_flags = struct.unpack_from("<I", data, pos + 8)[0]
    if not li_flags & 0x01:  # VolumeIDAndLocalBasePath
        return None
    if hdr >= 0x24:
        off = struct.unpack_from("<I", data, pos + 0x1C)[0]
        if off:
            start = pos + off
            end = start
            while end + 1 < len(data) and data[end:end + 2] != b"\0\0":
                end += 2
            p = data[start:end].decode("utf-16-le", "ignore")
            return p if _abs_win_path(p) else None
    off = struct.unpack_from("<I", data, pos + 0x10)[0]
    start = pos + off
    end = data.find(b"\0", start)
    p = data[start:end].decode("mbcs", "ignore") if end > start else ""
    return p if _abs_win_path(p) else None


def usage_userassist():
    """История запусков из проводника/меню Пуск/панели задач: {путь_exe: время}.
    Ярлыки (.lnk) разбираются до exe, на который они указывают."""
    import codecs
    import struct
    import winreg
    out = {}
    try:
        root = winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist")
    except OSError:
        return out
    i = 0
    while True:
        try:
            guid = winreg.EnumKey(root, i)
        except OSError:
            break
        i += 1
        try:
            ck = winreg.OpenKey(root, guid + r"\Count")
        except OSError:
            continue
        k = 0
        while True:
            try:
                name, data, _ = winreg.EnumValue(ck, k)
            except OSError:
                break
            k += 1
            if not isinstance(data, bytes) or len(data) < 68:
                continue
            path = codecs.decode(name, "rot_13")
            if path.startswith("{"):
                guid_part, _, rest = path.partition("}")
                base = KNOWN_FOLDERS.get(guid_part.upper() + "}")
                if not base:
                    continue
                path = base + rest
            if not _abs_win_path(path):
                continue
            t = _filetime(struct.unpack_from("<Q", data, 60)[0])
            if t <= 0:
                continue
            if path.lower().endswith(".lnk"):
                path = lnk_target(path)
                if not path:
                    continue
            key = os.path.normcase(path)
            out[key] = max(out.get(key, 0), t)
    return out


def usage_steam():
    """Steam: {appid: время последней игры} из appmanifest_*.acf всех библиотек."""
    import re
    import winreg
    out = {}
    try:
        sp = winreg.QueryValueEx(winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"), "SteamPath")[0]
    except OSError:
        return out
    sp = os.path.normpath(sp)
    libs = [sp]
    try:
        with open(j(sp, "steamapps", "libraryfolders.vdf"), encoding="utf-8", errors="ignore") as f:
            libs += [os.path.normpath(p.replace("\\\\", "\\")) for p in re.findall(r'"path"\s+"([^"]+)"', f.read())]
    except OSError:
        pass
    for lib in dict.fromkeys(os.path.normcase(x) for x in libs):
        for m in glob.glob(j(lib, "steamapps", "appmanifest_*.acf")):
            try:
                with open(m, encoding="utf-8", errors="ignore") as f:
                    txt = f.read()
            except OSError:
                continue
            aid = re.search(r'"appid"\s+"(\d+)"', txt)
            lp = re.search(r'"LastPlayed"\s+"(\d+)"', txt)
            if aid and lp and int(lp.group(1)) > 0:
                out[aid.group(1)] = float(lp.group(1))
    return out


ATIME_BURST = 6  # столько программ «использовано» за один час = это сканирование, а не запуски


def _is_squirrel_launcher(path):
    """Update.exe приложений Squirrel (Discord, Slack, GitHub Desktop) — это их запуск, а не обновление."""
    if os.path.basename(path).lower() != "update.exe":
        return False
    try:
        return any(e.name.lower().startswith("app-") and e.is_dir() for e in os.scandir(os.path.dirname(path)))
    except OSError:
        return False


def _safe(fn, default):
    try:
        return fn()
    except Exception:
        return default


def fill_last_used(progs, progress=None):
    """Определяет время последнего запуска каждой программы по нескольким источникам.

    Каждый запуск засчитывается только той программе, чья папка — самая глубокая из подходящих
    (игра Steam не засчитывается самому Steam). Приоритет: Steam → история Пуск/проводника →
    BAM → Prefetch (только уникальные имена exe) → время доступа к exe (без «пачек» от сканеров)."""
    from collections import Counter
    ua = {p: t for p, t in _safe(usage_userassist, {}).items() if _is_usage_exe(p) or _is_squirrel_launcher(p)}
    bam = {p: t for p, t in _safe(usage_bam, {}).items() if _is_usage_exe(p)}
    pf = _safe(usage_prefetch, {})
    steam = _safe(usage_steam, {})
    use_atime = _safe(last_access_enabled, False)

    folders = {}  # папка (normcase) → индексы программ
    for n, pr in enumerate(progs):
        if pr["folder"]:
            folders.setdefault(os.path.normcase(pr["folder"]).rstrip("\\"), []).append(n)

    def owner(path):
        d = os.path.dirname(path)
        while True:
            if d in folders:
                return d
            parent = os.path.dirname(d)
            if parent == d:
                return None
            d = parent

    best = {}  # папка → (время, источник)

    def credit(folder, t, src):
        if folder and t > best.get(folder, (0, ""))[0]:
            best[folder] = (t, src)

    for path, t in ua.items():
        credit(owner(path), t, "история запусков")
    for path, t in bam.items():
        credit(owner(path), t, "BAM")

    folder_exes = {}
    for i, f in enumerate(folders):
        if progress:
            progress(i, len(folders), progs[folders[f][0]]["name"])
        folder_exes[f] = [(p, st) for p, st in _program_exes(f)
                          if owner(os.path.normcase(p)) == f and _is_usage_exe(p)]

    names = Counter(os.path.basename(p).lower()[:29] for ex in folder_exes.values() for p, _ in ex)
    atimes = {}
    for f, exes in folder_exes.items():
        for p, st in exes:
            key = os.path.basename(p).lower()[:29]
            if names[key] == 1:  # имя exe встречается только у одной программы
                credit(f, pf.get(key, 0), "Prefetch")
        if use_atime:
            installed = max((progs[n]["installed"] for n in folders[f]), default=0)
            lst = sorted((st.st_atime for p, st in exes
                          if not (installed and st.st_atime < installed + 2 * 86400)
                          and st.st_atime - st.st_mtime > 86400), reverse=True)
            if lst:
                atimes[f] = lst
    # «пачки»: часы, в которые якобы запускалось много разных программ, — это работа сканера/антивируса
    cnt = Counter(int(v[0] // 3600) for v in atimes.values())
    bursts = {h for h, c in cnt.items() if c >= ATIME_BURST}
    ignored = 0
    for f, lst in atimes.items():
        good = next((t for t in lst if int(t // 3600) not in bursts), 0)
        if good != lst[0]:
            ignored += 1
        credit(f, good, "доступ к файлу (≈)")

    for pr in progs:
        t, src = 0.0, ""
        key = pr.get("regkey", "")
        if key.lower().startswith("steam app "):
            st_t = steam.get(key[10:].strip(), 0)
            if st_t:
                t, src = st_t, "Steam"
        f = os.path.normcase(pr["folder"]).rstrip("\\") if pr["folder"] else None
        if f and f in best and best[f][0] > t:
            t, src = best[f]
            if len(folders[f]) > 1:
                src += " (общая папка)"
        pr["last"], pr["source"] = t, src
        pr["folder_key"] = f
        pr["shared"] = bool(f and len(folders[f]) > 1)
    return dict(userassist=len(ua), bam=len(bam), prefetch=len(pf), steam=len(steam),
                atime=use_atime, atime_ignored=ignored, admin=is_admin(),
                nested={f: [g for g in folders if g != f and g.startswith(f + "\\")] for f in folders})


def folder_size(folder, skip=()):
    """Размер папки без вложенных папок других программ."""
    skip = {os.path.normcase(x) for x in skip}
    total = 0
    stack = [folder]
    while stack:
        d = stack.pop()
        try:
            it = os.scandir(d)
        except OSError:
            continue
        with it:
            for e in it:
                try:
                    st = e.stat(follow_symlinks=False)
                except OSError:
                    continue
                if st.st_file_attributes & REPARSE:
                    continue
                if stat.S_ISDIR(st.st_mode):
                    if os.path.normcase(e.path) not in skip:
                        stack.append(e.path)
                else:
                    total += st.st_size
    return total


def split_command(cmd):
    cmd = cmd.strip()
    if cmd.startswith('"'):
        end = cmd.find('"', 1)
        if end > 0:
            return cmd[1:end], cmd[end + 1:].strip()
    low = cmd.lower()
    idx = low.find(".exe")
    if idx >= 0:
        return cmd[:idx + 4], cmd[idx + 4:].strip()
    parts = cmd.split(" ", 1)
    return parts[0], (parts[1] if len(parts) > 1 else "")


def run_uninstaller(cmd):
    """Запускает родной деинсталлятор программы (с UAC при необходимости)."""
    import re
    cmd = os.path.expandvars(cmd.strip())
    exe, args = split_command(cmd)
    if os.path.basename(exe).lower() in ("msiexec", "msiexec.exe"):
        args = re.sub(r"(?i)(^|\s)[/-]i(?=\s*\{)", r"\1/X", args)
        cmd = f'"{exe}" {args}'
    try:
        subprocess.Popen(cmd)
        return True
    except OSError as ex:
        if getattr(ex, "winerror", None) != 740:  # 740 = требуется повышение прав
            raise
    return ctypes.windll.shell32.ShellExecuteW(None, "runas", exe, args, None, 1) > 32


def desktop_dir():
    buf = ctypes.create_unicode_buffer(260)
    if ctypes.windll.shell32.SHGetFolderPathW(None, 0x0010, None, 0, buf) == 0 and buf.value:  # CSIDL_DESKTOPDIRECTORY
        return buf.value
    return j(U, "Desktop")


def create_desktop_shortcut():
    """Создаёт ярлык «Smart Cleaner» на рабочем столе. Возвращает путь к ярлыку."""
    if getattr(sys, "frozen", False):
        target, args, icon = sys.executable, "", sys.executable
        workdir = os.path.dirname(sys.executable)
    else:
        here = os.path.dirname(os.path.abspath(__file__))
        pyw = j(os.path.dirname(sys.executable), "pythonw.exe")
        target = pyw if os.path.exists(pyw) else sys.executable
        args = f'"{os.path.abspath(__file__)}"'
        ico = j(here, "icon.ico")
        icon = ico if os.path.exists(ico) else target
        workdir = here
    lnk = j(desktop_dir(), "Smart Cleaner.lnk")

    env = dict(os.environ, SC_LNK=lnk, SC_TARGET=target, SC_ARGS=args, SC_DIR=workdir, SC_ICON=icon + ",0")
    ps = ("$s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:SC_LNK);"
          "$s.TargetPath=$env:SC_TARGET;$s.Arguments=$env:SC_ARGS;$s.WorkingDirectory=$env:SC_DIR;"
          "$s.IconLocation=$env:SC_ICON;$s.Description='Smart Cleaner';$s.Save()")
    subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", ps], env=env,
                   check=True, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), timeout=30)
    return lnk


# ───────────────────────────── иконка ─────────────────────────────
def icon_rgba(n):
    """Пиксели иконки n×n: диск с зелёной дугой 'свободного места'."""
    rows = []
    c = (n - 1) / 2
    for y in range(n):
        row = []
        for x in range(n):
            dx, dy = x - c, y - c
            r = math.hypot(dx, dy) / (n / 2)
            ang = math.degrees(math.atan2(dx, -dy)) % 360
            if r > 0.97:
                row.append(None)
            elif r > 0.62:
                row.append((62, 207, 142) if ang < 250 else (79, 140, 255))
            elif r > 0.30:
                row.append((30, 31, 38))
            else:
                row.append((230, 230, 239))
        rows.append(row)
    return rows


def write_ico(path, sizes=(16, 32, 48, 64, 128, 256)):
    import struct
    images = []
    for n in sizes:
        px = icon_rgba(n)
        data = bytearray()
        for row in reversed(px):
            for p in row:
                data += bytes((p[2], p[1], p[0], 255)) if p else b"\0\0\0\0"
        mask_row = ((n + 31) // 32) * 4
        mask = bytes(mask_row * n)
        header = struct.pack("<IiiHHIIiiII", 40, n, n * 2, 1, 32, 0, len(data) + len(mask), 0, 0, 0, 0)
        images.append((n, header + bytes(data) + mask))
    out = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    for n, blob in images:
        out += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    for _, blob in images:
        out += blob
    with open(path, "wb") as f:
        f.write(out)


# ───────────────────────────── интерфейс ─────────────────────────────
BG, PANEL, PANEL2, FG, MUTED = "#17181f", "#21232d", "#2b2e3b", "#e8e8f0", "#9aa0b4"
ACC, ACC2, RED, GREEN, YEL = "#4f8cff", "#3a6fd8", "#ff5c6c", "#3ecf8e", "#f5c451"


class App(tk.Tk):
    def __init__(self):
        super().__init__()
        self.title(f"{APP_NAME} {APP_VER}" + ("  —  Администратор" if is_admin() else ""))
        sw, sh = self.winfo_screenwidth(), self.winfo_screenheight()
        w, h = min(1220, sw - 40), min(780, sh - 90)
        self.geometry(f"{w}x{h}+{max((sw - w) // 2, 0)}+{max((sh - h) // 2 - 20, 0)}")
        self.minsize(min(980, w), min(600, h))
        self.configure(bg=BG)
        self.q = queue.Queue()
        self.busy = None  # threading.Event текущей длительной задачи
        self._set_icon()
        self._style()
        self._header()
        self.nb = ttk.Notebook(self)
        self.nb.pack(fill="both", expand=True, padx=14, pady=(6, 0))
        self._tab_clean()
        self._tab_analyze()
        self._tab_dups()
        self._tab_programs()
        self._tab_tools()
        self.status = ttk.Label(self, text="Готово", style="Status.TLabel", anchor="w")
        self.status.pack(fill="x", padx=14, pady=8)
        self.after(80, self._poll)
        self.after(300, self.scan_categories)

    # ── инфраструктура
    def ui(self, fn, *a, **kw):
        self.q.put((fn, a, kw))

    def _poll(self):
        try:
            while True:
                fn, a, kw = self.q.get_nowait()
                try:
                    fn(*a, **kw)
                except tk.TclError:
                    pass  # элемент уже удалён из списка
                except Exception:
                    import traceback
                    traceback.print_exc()
        except queue.Empty:
            pass
        finally:
            self.after(80, self._poll)

    def set_status(self, text):
        self.status.config(text=text)

    def start_task(self, target, *args):
        if self.busy is not None:
            messagebox.showinfo(APP_NAME, "Дождитесь окончания текущей операции или нажмите «Стоп».")
            return None
        ev = threading.Event()
        self.busy = ev

        def wrap():
            try:
                target(ev, *args)
            except Exception as ex:  # не роняем приложение
                self.ui(messagebox.showerror, APP_NAME, f"Ошибка: {ex}")
            finally:
                self.ui(self._task_done)
        threading.Thread(target=wrap, daemon=True).start()
        return ev

    def _task_done(self):
        self.busy = None
        for pb in (self.c_pb, self.a_pb, self.d_pb):
            pb.stop()
            pb.config(mode="determinate", value=0)

    def stop_task(self):
        if self.busy is not None:
            self.busy.set()
            self.set_status("Останавливаю…")

    def _set_icon(self):
        try:
            n = 32
            img = tk.PhotoImage(width=n, height=n)
            px = icon_rgba(n)
            for y, row in enumerate(px):
                img.put("{" + " ".join("#%02x%02x%02x" % (p if p else (0, 0, 0)) for p in row) + "}", to=(0, y))
                for x, p in enumerate(row):
                    if p is None:
                        img.transparency_set(x, y, True)
            self._icon = img
            self.iconphoto(True, img)
        except Exception:
            pass

    def _style(self):
        s = ttk.Style(self)
        s.theme_use("clam")
        base = ("Segoe UI", 10)
        s.configure(".", background=BG, foreground=FG, font=base, bordercolor=PANEL2,
                    lightcolor=PANEL, darkcolor=PANEL, troughcolor=PANEL2, focuscolor=ACC)
        s.configure("TFrame", background=BG)
        s.configure("Card.TFrame", background=PANEL)
        s.configure("TLabel", background=BG, foreground=FG)
        s.configure("Card.TLabel", background=PANEL, foreground=FG)
        s.configure("CardMuted.TLabel", background=PANEL, foreground=MUTED, font=("Segoe UI", 9))
        s.configure("Muted.TLabel", foreground=MUTED)
        s.configure("Title.TLabel", font=("Segoe UI Semibold", 18))
        s.configure("Big.TLabel", font=("Segoe UI Semibold", 13))
        s.configure("Status.TLabel", foreground=MUTED)
        s.configure("TButton", background=PANEL2, foreground=FG, padding=(14, 7), borderwidth=0)
        s.map("TButton", background=[("active", "#383c4d"), ("disabled", PANEL)], foreground=[("disabled", MUTED)])
        s.configure("Accent.TButton", background=ACC, foreground="white", font=("Segoe UI Semibold", 10))
        s.map("Accent.TButton", background=[("active", ACC2)])
        s.configure("Danger.TButton", background="#7a2a35", foreground="white")
        s.map("Danger.TButton", background=[("active", RED)])
        s.configure("TNotebook", background=BG, borderwidth=0, tabmargins=(0, 0, 0, 0))
        s.configure("TNotebook.Tab", background=PANEL, foreground=MUTED, padding=(18, 8), borderwidth=0,
                    font=("Segoe UI Semibold", 10))
        s.map("TNotebook.Tab", background=[("selected", PANEL2)], foreground=[("selected", FG)])
        s.configure("Treeview", background=PANEL, fieldbackground=PANEL, foreground=FG, rowheight=26,
                    borderwidth=0)
        s.map("Treeview", background=[("selected", ACC2)], foreground=[("selected", "white")])
        s.configure("Treeview.Heading", background=PANEL2, foreground=MUTED, borderwidth=0, padding=(6, 5),
                    font=("Segoe UI Semibold", 9))
        s.map("Treeview.Heading", background=[("active", "#383c4d")])
        s.configure("Horizontal.TProgressbar", background=ACC, troughcolor=PANEL2, borderwidth=0, thickness=8)
        s.configure("Red.Horizontal.TProgressbar", background=RED, troughcolor=PANEL2, borderwidth=0, thickness=8)
        s.configure("Yel.Horizontal.TProgressbar", background=YEL, troughcolor=PANEL2, borderwidth=0, thickness=8)
        s.configure("TCombobox", fieldbackground=PANEL2, background=PANEL2, foreground=FG, arrowcolor=FG,
                    padding=5)
        s.map("TCombobox", fieldbackground=[("readonly", PANEL2)], foreground=[("readonly", FG)])
        s.configure("TEntry", fieldbackground=PANEL2, foreground=FG, insertcolor=FG, padding=5)
        s.configure("TSpinbox", fieldbackground=PANEL2, foreground=FG, arrowcolor=FG, padding=5)
        s.configure("Vertical.TScrollbar", background=PANEL2, troughcolor=PANEL, arrowcolor=MUTED, borderwidth=0)
        s.configure("TPanedwindow", background=BG)
        self.option_add("*TCombobox*Listbox.background", PANEL2)
        self.option_add("*TCombobox*Listbox.foreground", FG)
        self.option_add("*TCombobox*Listbox.selectBackground", ACC)

    def _tree(self, parent, columns, headings, widths, show="tree headings", selectmode="extended"):
        frame = ttk.Frame(parent)
        tree = ttk.Treeview(frame, columns=columns, show=show, selectmode=selectmode)
        for c, h, w in zip(("#0",) + tuple(columns), headings, widths):
            tree.heading(c, text=h, anchor="w")
            tree.column(c, width=w, minwidth=40, stretch=(c in ("#0", columns[-1])), anchor="w")
        sb = ttk.Scrollbar(frame, orient="vertical", command=tree.yview)
        tree.configure(yscrollcommand=sb.set)
        tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        tree.tag_configure("group", background=PANEL2, font=("Segoe UI Semibold", 10))
        tree.tag_configure("muted", foreground=MUTED)
        tree.tag_configure("good", foreground=GREEN)
        tree.tag_configure("warn", foreground=YEL)
        return frame, tree

    # ── шапка с дисками
    def _header(self):
        top = ttk.Frame(self)
        top.pack(fill="x", padx=14, pady=(12, 4))
        left = ttk.Frame(top)
        left.pack(side="left", fill="y")
        ttk.Label(left, text="Smart Cleaner", style="Title.TLabel").pack(anchor="w")
        ttk.Label(left, text="Умная и безопасная очистка дисков", style="Muted.TLabel").pack(anchor="w")
        self.drives_frame = ttk.Frame(top)
        self.drives_frame.pack(side="right")
        self.refresh_drives()

    def refresh_drives(self):
        for w in self.drives_frame.winfo_children():
            w.destroy()
        self.drives = list_drives()
        for d in self.drives:
            card = ttk.Frame(self.drives_frame, style="Card.TFrame", padding=(12, 8))
            card.pack(side="left", padx=(8, 0))
            frac = d["used"] / d["total"] if d["total"] else 0
            ttk.Label(card, text=f'{d["root"][:2]}  {d["label"]}', style="Card.TLabel",
                      font=("Segoe UI Semibold", 10)).pack(anchor="w")
            st = "Red.Horizontal.TProgressbar" if frac > 0.9 else (
                "Yel.Horizontal.TProgressbar" if frac > 0.75 else "Horizontal.TProgressbar")
            pb = ttk.Progressbar(card, length=170, maximum=100, value=frac * 100, style=st)
            pb.pack(anchor="w", pady=4)
            ttk.Label(card, text=f'свободно {human(d["free"])} из {human(d["total"])}',
                      style="CardMuted.TLabel").pack(anchor="w")
        if hasattr(self, "a_drive"):
            self.a_drive["values"] = self._drive_choices()

    def _drive_choices(self):
        return [f'{d["root"]}  {d["label"]}  ({human(d["used"])} занято)' for d in self.drives]

    # ═════════════════════ вкладка «Очистка» ═════════════════════
    def _tab_clean(self):
        tab = ttk.Frame(self.nb, padding=12)
        self.nb.add(tab, text="  Очистка  ")
        bar_ = ttk.Frame(tab)
        bar_.pack(fill="x")
        self.c_total = ttk.Label(bar_, text="Сканирую…", style="Big.TLabel")
        self.c_total.pack(side="left")
        ttk.Button(bar_, text="Очистить выбранное", style="Accent.TButton",
                   command=self.clean_selected).pack(side="right")
        ttk.Button(bar_, text="Пересканировать", command=self.scan_categories).pack(side="right", padx=6)
        ttk.Button(bar_, text="Снять всё", command=lambda: self._check_all(False)).pack(side="right")
        ttk.Button(bar_, text="Выбрать всё", command=lambda: self._check_all(True)).pack(side="right", padx=6)
        hint = "Кликните по строке, чтобы включить/выключить. Удаляются только кэши и временные файлы."
        if not is_admin():
            hint += "  Для системных пунктов нужны права администратора (вкладка «Инструменты»)."
        ttk.Label(tab, text=hint, style="Muted.TLabel").pack(anchor="w", pady=(6, 6))
        self.c_pb = ttk.Progressbar(tab, mode="determinate")
        self.c_pb.pack(fill="x", pady=(0, 8))
        frame, self.ctree = self._tree(tab, ("size", "files", "desc"),
                                       ("Категория", "Размер", "Файлов", "Описание"), (360, 110, 80, 500))
        frame.pack(fill="both", expand=True)
        self.checked = {c["id"]: c["on"] for c in CATEGORIES}
        self.cat_by_id = {c["id"]: c for c in CATEGORIES}
        self.cat_found = {}
        self.groups = {}
        for c in CATEGORIES:
            g = c["group"]
            if g not in self.groups:
                self.groups[g] = self.ctree.insert("", "end", iid="g:" + g, text=g, open=True, tags=("group",))
            desc = c["desc"] + ("  [админ]" if c["admin"] and not is_admin() else "")
            self.ctree.insert(self.groups[g], "end", iid=c["id"], text=c["name"], values=("…", "", desc))
        self._refresh_checks()
        self.ctree.bind("<Button-1>", self._on_cat_click)

    def _refresh_checks(self, force=False):
        for g, gid in self.groups.items():
            kids = self.ctree.get_children(gid)
            states = [self.checked[k] for k in kids]
            mark = "☑" if all(states) else ("◩" if any(states) else "☐")
            tot = sum(self.cat_found.get(k, (0, 0))[0] for k in kids)
            self.ctree.item(gid, text=f"{mark}  {g}", values=(human(tot) if self.cat_found else "", "", ""))
            for k in kids:
                self.ctree.item(k, text=("☑  " if self.checked[k] else "☐  ") + self.cat_by_id[k]["name"])
        total = sum(v[0] for k, v in self.cat_found.items() if self.checked.get(k))
        if self.cat_found and (self.busy is None or force):
            self.c_total.config(text=f"Можно освободить: {human(total)}")

    def _on_cat_click(self, ev):
        if "indicator" in self.ctree.identify_element(ev.x, ev.y):
            return
        iid = self.ctree.identify_row(ev.y)
        if not iid:
            return
        if iid.startswith("g:"):
            kids = self.ctree.get_children(iid)
            new = not all(self.checked[k] for k in kids)
            for k in kids:
                self.checked[k] = new
        else:
            self.checked[iid] = not self.checked[iid]
        self._refresh_checks()

    def _check_all(self, val):
        for k in self.checked:
            self.checked[k] = val
        self._refresh_checks()

    def scan_categories(self):
        self.c_total.config(text="Сканирую…")
        self.start_task(self._scan_cats_worker, False)

    def clean_selected(self):
        sel = [k for k, v in self.checked.items() if v]
        if not sel:
            messagebox.showinfo(APP_NAME, "Ничего не выбрано.")
            return
        total = sum(self.cat_found.get(k, (0, 0))[0] for k in sel)
        names = "\n".join("•  " + self.cat_by_id[k]["name"] for k in sel)
        if "recycle" in sel:
            rsize, ritems = recycle_info()
            note = (f"⚠ Корзина ({ritems} объектов, {human(rsize)}) будет очищена БЕЗВОЗВРАТНО.\n"
                    "Остальные пункты — только кэши и временные файлы.")
        else:
            note = "Личные файлы не затрагиваются — только кэши и временные файлы."
        if not messagebox.askyesno(APP_NAME, f"Удалить ~{human(total)}?\n\n{names}\n\n{note}\n"
                                             "Занятые программами файлы будут пропущены.\n"
                                             "Совет: закройте браузеры и игры перед очисткой.",
                                   icon="warning" if "recycle" in sel else "question"):
            return
        self.start_task(self._scan_cats_worker, True)

    def _scan_cats_worker(self, ev, delete):
        ids = [c["id"] for c in CATEGORIES if (self.checked[c["id"]] or not delete)]
        self.ui(self.c_pb.config, maximum=len(ids), value=0)
        free_before = shutil.disk_usage(os.path.splitdrive(WIN)[0] + "\\").free
        removed_total = 0
        for i, cid in enumerate(ids):
            if ev.is_set():
                break
            cat = self.cat_by_id[cid]
            self.ui(self.set_status, ("Очищаю: " if delete else "Анализирую: ") + cat["name"])
            found, files, removed = process_category(cat, delete, ev)
            removed_total += removed
            if delete:
                left = max(found - removed, 0)
                self.ui(self.cat_found.__setitem__, cid, (left, 0))
                vals = (human(left), "", f"Удалено {human(removed)}" + (
                    f", осталось {human(left)} (заняты/нет прав)" if left > 2 ** 20 else ""))
                self.ui(self.ctree.item, cid, values=vals, tags=("good",))
            else:
                self.ui(self.cat_found.__setitem__, cid, (found, files))
                desc = cat["desc"] + ("  [админ]" if cat["admin"] and not is_admin() else "")
                tag = () if found else ("muted",)
                self.ui(self.ctree.item, cid, values=(human(found) if found else "—", files or "", desc), tags=tag)
            self.ui(self.c_pb.config, value=i + 1)
            self.ui(self._refresh_checks)
        if delete:
            free_after = shutil.disk_usage(os.path.splitdrive(WIN)[0] + "\\").free
            msg = (f"Готово! Удалено {human(removed_total)}.\n"
                   f"Свободное место на системном диске: {human(free_before)} → {human(free_after)}")
            self.ui(self.c_total.config, text=f"Удалено: {human(removed_total)}")
            self.ui(self.set_status, msg.replace("\n", "  "))
            self.ui(self.refresh_drives)
            self.ui(messagebox.showinfo, APP_NAME, msg)
        else:
            self.ui(self._refresh_checks, True)
            self.ui(self.set_status, "Анализ завершён. Отметьте нужное и нажмите «Очистить выбранное».")

    # ═════════════════════ вкладка «Анализ диска» ═════════════════════
    def _tab_analyze(self):
        tab = ttk.Frame(self.nb, padding=12)
        self.nb.add(tab, text="  Анализ диска  ")
        top = ttk.Frame(tab)
        top.pack(fill="x")
        ttk.Label(top, text="Диск:").pack(side="left")
        self.a_drive = ttk.Combobox(top, state="readonly", width=46, values=self._drive_choices())
        if self.drives:
            self.a_drive.current(0)
        self.a_drive.pack(side="left", padx=6)
        ttk.Button(top, text="Папка…", command=self._pick_analyze_folder).pack(side="left")
        ttk.Button(top, text="Анализировать", style="Accent.TButton", command=self.analyze_start).pack(side="left", padx=6)
        ttk.Button(top, text="Стоп", command=self.stop_task).pack(side="left")
        self.a_info = ttk.Label(top, text="", style="Muted.TLabel")
        self.a_info.pack(side="left", padx=12)
        self.a_pb = ttk.Progressbar(tab, mode="determinate")
        self.a_pb.pack(fill="x", pady=8)
        self.a_custom = None

        paned = ttk.PanedWindow(tab, orient="horizontal")
        paned.pack(fill="both", expand=True)
        left = ttk.Frame(paned)
        right = ttk.Frame(paned)
        paned.add(left, weight=1)
        paned.add(right, weight=1)

        ttk.Label(left, text="Папки (раскрывайте стрелкой)", style="Muted.TLabel").pack(anchor="w")
        f1, self.atree = self._tree(left, ("size", "pct", "files"), ("Папка", "Размер", "Доля", "Файлов"),
                                    (250, 90, 150, 70))
        f1.pack(fill="both", expand=True)
        self.atree.bind("<<TreeviewOpen>>", self._on_atree_open)
        self.atree.bind("<Double-1>", lambda e: self._open_selected(self.atree))
        self.anode = {}

        self.a_nb = ttk.Notebook(right)
        self.a_nb.pack(fill="both", expand=True)
        recf = ttk.Frame(self.a_nb)
        bigf = ttk.Frame(self.a_nb)
        typf = ttk.Frame(self.a_nb)
        self.a_nb.add(recf, text="Рекомендации")
        self.a_nb.add(bigf, text="Большие файлы")
        self.a_nb.add(typf, text="Типы файлов")
        f2, self.rtree = self._tree(recf, ("size", "path"), ("Что найдено", "Размер", "Путь"), (300, 90, 300))
        f2.pack(fill="both", expand=True)
        self.rtree.bind("<Double-1>", lambda e: self._open_selected(self.rtree))
        f3, self.btree = self._tree(bigf, ("size", "date", "path"), ("Файл", "Размер", "Изменён", "Путь"),
                                    (200, 90, 90, 300))
        f3.pack(fill="both", expand=True)
        self.btree.bind("<Double-1>", lambda e: self._open_selected(self.btree))
        f4, self.ttree = self._tree(typf, ("size", "count", "pct"), ("Тип", "Размер", "Файлов", "Доля"),
                                    (120, 100, 90, 200), selectmode="browse")
        f4.pack(fill="both", expand=True)
        self.tpaths = {}  # str(tree) → {iid: путь}
        for t in (self.atree, self.rtree, self.btree):
            t.bind("<<TreeviewSelect>>", lambda e, t=t: setattr(self, "last_tree", t), add="+")

        btns = ttk.Frame(tab)
        btns.pack(fill="x", pady=(8, 0))
        ttk.Label(btns, text="Выделите элементы (Ctrl/Shift — несколько):", style="Muted.TLabel").pack(side="left")
        ttk.Button(btns, text="Удалить навсегда", style="Danger.TButton",
                   command=lambda: self._delete_from_analyzer(True)).pack(side="right")
        ttk.Button(btns, text="В корзину", command=lambda: self._delete_from_analyzer(False)).pack(side="right", padx=6)
        ttk.Button(btns, text="Показать в проводнике", command=self._open_focused).pack(side="right")

    def _pick_analyze_folder(self):
        d = filedialog.askdirectory(title="Выберите папку для анализа")
        if d:
            self.a_custom = os.path.normpath(d)
            vals = list(self.a_drive["values"])
            label = f"Папка: {self.a_custom}"
            vals = [v for v in vals if not v.startswith("Папка: ")] + [label]
            self.a_drive["values"] = vals
            self.a_drive.set(label)

    def _analyze_target(self):
        v = self.a_drive.get()
        if v.startswith("Папка: "):
            return v[len("Папка: "):]
        return v.split()[0] if v else None

    def _busy_msg(self):
        if self.busy is not None:
            messagebox.showinfo(APP_NAME, "Дождитесь окончания текущей операции или нажмите «Стоп».")
            return True
        return False

    def analyze_start(self):
        root = self._analyze_target()
        if not root or not os.path.isdir(root):
            messagebox.showwarning(APP_NAME, "Выберите диск или папку.")
            return
        if self._busy_msg():
            return
        for t in (self.atree, self.rtree, self.btree, self.ttree):
            t.delete(*t.get_children())
        self.anode.clear()
        self.tpaths.pop(str(self.btree), None)
        self.tpaths.pop(str(self.rtree), None)
        self.a_pb.config(mode="indeterminate")
        self.a_pb.start(12)
        self.a_info.config(text="Сканирую… (весь диск — 1–5 минут)")
        self.start_task(self._analyze_worker, root)

    def _analyze_worker(self, ev, root):
        t0 = time.time()

        def prog(count, path):
            self.ui(self.set_status, f"Файлов: {count:,}   {path}".replace(",", " "))
        res = analyze(root, ev, prog)
        res["time"] = time.time() - t0
        res["stopped"] = ev.is_set()
        self.ui(self._show_analysis, res)

    def _show_analysis(self, res):
        root = res["root"]
        stopped = " (прервано — данные неполные)" if res["stopped"] else ""
        self.a_info.config(text=f"{human(root.size)} в {res['count']:,} файлах, {res['time']:.0f} с{stopped}".replace(",", " "))
        self.set_status("Анализ завершён. Двойной клик — показать в проводнике.")
        # дерево папок
        iid = self.atree.insert("", "end", text=root.path, values=(human(root.size), bar(1.0), root.files), open=True)
        self.anode[iid] = root
        self._fill_atree(iid, root)
        # большие файлы
        for size, path in res["big"]:
            try:
                mt = safe_date(os.path.getmtime(path))
            except OSError:
                mt = ""
            i = self.btree.insert("", "end", text=os.path.basename(path), values=(human(size), mt, path))
            self._setp(self.btree, i, path)
        # типы
        tot = root.size or 1
        for ext, (size, cnt) in sorted(res["types"].items(), key=lambda kv: kv[1][0], reverse=True)[:150]:
            self.ttree.insert("", "end", text=ext or "(без расширения)", values=(human(size), cnt, bar(size / tot, 10)))
        # рекомендации
        rec, rt = res["rec"], res["rec_tot"]
        groups = {}
        for low, node in rec["junkdirs"]:
            groups.setdefault(JUNK_DIRS[low], []).append((node.size, node.path))
        self.rec_nodes = {node.path: node for _, node in rec["junkdirs"]}
        sections = [(title, sorted(items, reverse=True), sum(s for s, _ in items)) for title, items in groups.items()]
        sections += [
            ("Временные и мусорные файлы (*.tmp, *.dmp, *.crdownload…)", rec["temp"].sorted(), rt["temp"]),
            ("Большие логи (*.log > 10 МБ)", rec["logs"].sorted(), rt["logs"]),
            ("Старые установщики и архивы в «Загрузках» (> 30 дней)", rec["inst"].sorted(), rt["inst"]),
            ("Большие видео (> 500 МБ) — проверьте, нужны ли", rec["video"].sorted(), rt["video"]),
        ]
        any_rec = False
        for title, items, total in sorted(sections, key=lambda s: s[2], reverse=True):
            if not items or total < 2 ** 20:
                continue
            any_rec = True
            g = self.rtree.insert("", "end", text=f"{title}  ({len(items)})", values=(human(total), ""),
                                  tags=("group",), open=False)
            for size, path in items[:400]:
                i = self.rtree.insert(g, "end", text=os.path.basename(path), values=(human(size), path))
                self._setp(self.rtree, i, path)
        if not any_rec:
            self.rtree.insert("", "end", text="Явного мусора не найдено", values=("", ""), tags=("good",))
        self.a_nb.select(0)

    def _fill_atree(self, parent_iid, node):
        tot = node.size or 1
        kids = sorted(node.children, key=lambda n: n.size, reverse=True)
        for k in kids[:500]:
            tag = ("muted",) if k.prot else ()
            i = self.atree.insert(parent_iid, "end", text=k.name, values=(human(k.size), bar(k.size / tot), k.files), tags=tag)
            self.anode[i] = k
            if k.children:
                self.atree.insert(i, "end", text="…", tags=("dummy",))
        if len(kids) > 500:
            self.atree.insert(parent_iid, "end", text=f"…и ещё {len(kids) - 500} папок", tags=("muted",))
        if node.own and node.children:
            self.atree.insert(parent_iid, "end", text="[файлы в этой папке]",
                              values=(human(node.own), bar(node.own / tot), ""), tags=("muted",))

    def _on_atree_open(self, _ev):
        iid = self.atree.focus()
        kids = self.atree.get_children(iid)
        if len(kids) == 1 and "dummy" in self.atree.item(kids[0], "tags"):
            self.atree.delete(kids[0])
            self._fill_atree(iid, self.anode[iid])

    def _paths_of(self, tree):
        out = []
        for iid in tree.selection():
            if tree is self.atree:
                n = self.anode.get(iid)
                if n:
                    out.append(n.path)
            elif self._getp(tree, iid):
                out.append(self._getp(tree, iid))
        return out

    def _setp(self, tree, iid, path):
        self.tpaths.setdefault(str(tree), {})[iid] = path

    def _getp(self, tree, iid):
        return self.tpaths.get(str(tree), {}).get(iid)

    def _focused_tree(self):
        return getattr(self, "last_tree", self.atree)

    def _open_selected(self, tree):
        p = self._paths_of(tree)
        if p:
            open_in_explorer(p[0])

    def _open_focused(self):
        self._open_selected(self._focused_tree())

    def _delete_from_analyzer(self, permanent):
        tree = self._focused_tree()
        self._delete_paths(tree, self._paths_of(tree), permanent)

    def _delete_paths(self, tree, paths, permanent):
        if not paths:
            messagebox.showinfo(APP_NAME, "Сначала выделите файлы или папки в списке.")
            return
        blocked = [p for p in paths if is_protected(p)]
        paths = [p for p in paths if not is_protected(p)]
        # не удаляем вложенное дважды
        paths = [p for p in paths if not any(p != q and nc(p).startswith(nc(q) + os.sep) for q in paths)]
        if blocked:
            messagebox.showwarning(APP_NAME, "Эти пути защищены и не будут удалены:\n\n" +
                                   "\n".join(blocked[:10]) + ("\n…" if len(blocked) > 10 else ""))
        if not paths:
            return
        by_path = dict(getattr(self, "rec_nodes", {}))
        by_path.update({n.path: n for n in self.anode.values()})
        total = 0
        for p in paths:
            if os.path.isdir(p):
                n = by_path.get(p)
                total += n.size if n else 0
            else:
                try:
                    total += os.path.getsize(p)
                except OSError:
                    pass
        lst = "\n".join(paths[:12]) + (f"\n…и ещё {len(paths) - 12}" if len(paths) > 12 else "")
        if permanent:
            ok = messagebox.askyesno(APP_NAME, f"УДАЛИТЬ НАВСЕГДА {len(paths)} объект(ов), ~{human(total)}?\n\n{lst}\n\n"
                                               "Восстановить будет НЕЛЬЗЯ.", icon="warning")
        else:
            ok = messagebox.askyesno(APP_NAME, f"Переместить в корзину {len(paths)} объект(ов), ~{human(total)}?\n\n{lst}\n\n"
                                               "Место освободится после очистки корзины.")
        if not ok:
            return
        self.set_status("Удаляю…")
        self.start_task(self._delete_worker, paths, permanent)

    def _delete_worker(self, ev, paths, permanent):
        failed = []
        if permanent:
            for p in paths:
                try:
                    delete_forever(p)
                except OSError:
                    pass
                if os.path.exists(p):
                    failed.append(p)
        else:
            send_to_recycle(paths)
            failed = [p for p in paths if os.path.exists(p)]
        self.ui(self._after_delete, paths, failed)

    def _after_delete(self, paths, failed):
        gone = set(nc(p) for p in paths if p not in failed)
        for t in (self.atree, self.rtree, self.btree, self.dtree):
            for iid in list(self._all_items(t)):
                p = self.anode[iid].path if t is self.atree and iid in self.anode else self._getp(t, iid)
                if p and nc(p) in gone and t.exists(iid):
                    t.delete(iid)
        self.refresh_drives()
        msg = f"Готово: {len(paths) - len(failed)} из {len(paths)}."
        if failed:
            msg += f"  Не удалось (заняты/нет прав): {len(failed)}"
        self.set_status(msg)
        if failed:
            messagebox.showwarning(APP_NAME, msg + "\n\n" + "\n".join(failed[:10]))

    def _all_items(self, tree, parent=""):
        for i in tree.get_children(parent):
            yield i
            yield from self._all_items(tree, i)

    # ═════════════════════ вкладка «Дубликаты» ═════════════════════
    def _tab_dups(self):
        tab = ttk.Frame(self.nb, padding=12)
        self.nb.add(tab, text="  Дубликаты  ")
        top = ttk.Frame(tab)
        top.pack(fill="x")
        ttk.Label(top, text="Где искать:").pack(side="left")
        self.d_path = tk.StringVar(value=U)
        ttk.Entry(top, textvariable=self.d_path, width=50).pack(side="left", padx=6)
        ttk.Button(top, text="Обзор…", command=lambda: self.d_path.set(
            os.path.normpath(filedialog.askdirectory() or self.d_path.get()))).pack(side="left")
        ttk.Label(top, text="  мин. размер, МБ:").pack(side="left")
        self.d_min = tk.StringVar(value="1")
        ttk.Spinbox(top, from_=0, to=10000, textvariable=self.d_min, width=6).pack(side="left", padx=6)
        ttk.Button(top, text="Найти дубликаты", style="Accent.TButton", command=self.dups_start).pack(side="left", padx=6)
        ttk.Button(top, text="Стоп", command=self.stop_task).pack(side="left")
        self.d_info = ttk.Label(tab, text="Сравнение идёт по содержимому файлов (хэш BLAKE2), а не по именам. "
                                          "Системные папки пропускаются.", style="Muted.TLabel")
        self.d_info.pack(anchor="w", pady=(8, 0))
        self.d_pb = ttk.Progressbar(tab, mode="determinate")
        self.d_pb.pack(fill="x", pady=8)
        f, self.dtree = self._tree(tab, ("size", "date", "path"), ("Файл", "Размер", "Изменён", "Путь"),
                                   (280, 90, 90, 500))
        f.pack(fill="both", expand=True)
        self.dtree.bind("<Double-1>", lambda e: self._open_selected(self.dtree))
        btns = ttk.Frame(tab)
        btns.pack(fill="x", pady=(8, 0))
        ttk.Button(btns, text="Авто-выбор лишних копий", command=self._dups_autoselect).pack(side="left")
        ttk.Label(btns, text="  (в каждой группе остаётся самый старый файл)", style="Muted.TLabel").pack(side="left")
        ttk.Button(btns, text="Удалить навсегда", style="Danger.TButton",
                   command=lambda: self._delete_paths(self.dtree, self._paths_of(self.dtree), True)).pack(side="right")
        ttk.Button(btns, text="В корзину", command=lambda: self._delete_paths(
            self.dtree, self._paths_of(self.dtree), False)).pack(side="right", padx=6)
        ttk.Button(btns, text="Показать в проводнике", command=lambda: self._open_selected(self.dtree)).pack(side="right")
        self.dgroups = []

    def dups_start(self):
        root = self.d_path.get().strip()
        if not os.path.isdir(root):
            messagebox.showwarning(APP_NAME, "Папка не найдена.")
            return
        try:
            mn = max(0.0, float(self.d_min.get().replace(",", "."))) * 2 ** 20
        except ValueError:
            mn = 2 ** 20
        if self._busy_msg():
            return
        self.dtree.delete(*self.dtree.get_children())
        self.tpaths.pop(str(self.dtree), None)
        self.d_pb.config(mode="indeterminate")
        self.d_pb.start(12)
        self.start_task(self._dups_worker, root, max(int(mn), 1))

    def _dups_worker(self, ev, root, mn):
        groups = find_duplicates(root, mn, ev, lambda s: self.ui(self.set_status, s))
        self.ui(self._show_dups, groups, ev.is_set())

    def _show_dups(self, groups, stopped):
        self.dgroups = []
        waste = 0
        for size, files in groups:
            files = sorted(files, key=lambda f: f[1])
            waste += size * (len(files) - 1)
            g = self.dtree.insert("", "end", text=f"{len(files)} копии · {os.path.basename(files[0][0])}",
                                  values=(human(size * (len(files) - 1)) + " лишних", "", ""), tags=("group",), open=True)
            iids = []
            for path, mt in files:
                i = self.dtree.insert(g, "end", text=os.path.basename(path),
                                      values=(human(size), safe_date(mt), path))
                self._setp(self.dtree, i, path)
                iids.append(i)
            self.dgroups.append(iids)
        txt = f"Найдено групп: {len(groups)}, можно освободить: {human(waste)}"
        if stopped:
            txt += " (поиск прерван)"
        if not groups:
            txt = "Дубликатов не найдено" if not stopped else "Поиск прерван."
        self.d_info.config(text=txt)
        self.set_status(txt)

    def _dups_autoselect(self):
        sel = []
        for iids in self.dgroups:
            alive = [i for i in iids if self.dtree.exists(i)]
            sel += alive[1:]
        self.dtree.selection_set(sel)
        self.dtree.focus_set()
        self.set_status(f"Выбрано лишних копий: {len(sel)}. Нажмите «В корзину» или «Удалить навсегда».")

    # ═════════════════════ вкладка «Программы» ═════════════════════
    P_FILTERS = [("Все программы", None), ("Не запускались более 30 дней", 30), ("Более 90 дней", 90),
                 ("Более 180 дней", 180), ("Более 1 года", 365), ("Нет данных о запуске", -1)]

    def _tab_programs(self):
        tab = ttk.Frame(self.nb, padding=12)
        self.nb.add(tab, text="  Программы  ")
        self.p_tab = tab
        top = ttk.Frame(tab)
        top.pack(fill="x")
        ttk.Label(top, text="Показать:").pack(side="left")
        self.p_filter = ttk.Combobox(top, state="readonly", width=30, values=[f[0] for f in self.P_FILTERS])
        self.p_filter.current(2)
        self.p_filter.pack(side="left", padx=6)
        self.p_filter.bind("<<ComboboxSelected>>", lambda e: self._render_programs())
        ttk.Label(top, text="  Поиск:").pack(side="left")
        self.p_search = tk.StringVar()
        self.p_search.trace_add("write", lambda *a: self._render_programs())
        ttk.Entry(top, textvariable=self.p_search, width=22).pack(side="left", padx=6)
        self.p_sys = tk.BooleanVar(value=False)
        tk.Checkbutton(top, text="системные компоненты и библиотеки", variable=self.p_sys,
                       command=self._render_programs, bg=BG, fg=MUTED, selectcolor=PANEL2,
                       activebackground=BG, activeforeground=FG, font=("Segoe UI", 9)).pack(side="left", padx=6)
        ttk.Button(top, text="Обновить", command=self.load_programs).pack(side="right")
        self.p_info = ttk.Label(tab, text="Откройте вкладку — список загрузится автоматически.", style="Muted.TLabel")
        self.p_info.pack(anchor="w", pady=(8, 0))
        self.p_pb = ttk.Progressbar(tab, mode="determinate")
        self.p_pb.pack(fill="x", pady=8)
        cols = ("last", "days", "size", "installed", "publisher", "source")
        f, self.ptree = self._tree(tab, cols,
                                   ("Программа", "Последний запуск", "Дней назад", "Размер", "Установлена",
                                    "Издатель", "Источник данных"),
                                   (300, 120, 90, 90, 95, 170, 150), show="tree headings", selectmode="browse")
        f.pack(fill="both", expand=True)
        self.ptree.tag_configure("old", foreground=RED)
        self.ptree.tag_configure("mid", foreground=YEL)
        self.ptree.tag_configure("sys", foreground=MUTED)
        self.ptree.bind("<Double-1>", lambda e: self._open_program_folder())
        self.p_sort = ("days", True)
        for c in ("#0",) + cols:
            self.ptree.heading(c, command=lambda c=c: self._sort_programs(c))
        btns = ttk.Frame(tab)
        btns.pack(fill="x", pady=(8, 0))
        ttk.Label(btns, text="Удаление идёт через родной деинсталлятор программы — как в «Параметрах Windows».",
                  style="Muted.TLabel").pack(side="left")
        ttk.Button(btns, text="Удалить программу…", style="Danger.TButton",
                   command=self._uninstall_selected).pack(side="right")
        ttk.Button(btns, text="Открыть папку", command=self._open_program_folder).pack(side="right", padx=6)
        ttk.Button(btns, text="Приложения Windows", command=lambda: os.startfile("ms-settings:appsfeatures")).pack(side="right")
        self.progs = []
        self.p_loading = False
        self.p_loaded = False
        self.nb.bind("<<NotebookTabChanged>>", self._on_tab_changed, add="+")

    def _on_tab_changed(self, _e=None):
        try:
            if self.nb.select() == str(self.p_tab) and not self.p_loaded and not self.p_loading:
                self.load_programs()
        except tk.TclError:
            pass

    def load_programs(self):
        if self.p_loading:
            return
        self.p_loading = True
        self.p_info.config(text="Читаю список программ и историю запусков…")
        self.ptree.delete(*self.ptree.get_children())

        def work():
            try:
                progs = list_programs()

                def prog(i, n, name):
                    if i % 3 == 0:
                        self.ui(self.p_pb.config, maximum=n, value=i)
                        self.ui(self.set_status, f"Программы: {i}/{n}  {name}")
                stats = fill_last_used(progs, prog)
                self.ui(self._programs_ready, progs, stats)
                # размеры для программ, у которых его нет в реестре
                nested = stats.get("nested", {})
                missing = [p for p in progs if not p["size"] and p["folder"]]
                sizes = {}
                for i, p in enumerate(missing):
                    f = p.get("folder_key")
                    if f not in sizes:
                        sizes[f] = folder_size(p["folder"], nested.get(f, ()))
                    p["size"] = sizes[f]
                    self.ui(self.p_pb.config, maximum=max(len(missing), 1), value=i + 1)
                    self.ui(self.set_status, f"Считаю размеры папок: {i + 1}/{len(missing)}  {p['name']}")
                    if i % 5 == 4:
                        self.ui(self._render_programs)
                self.ui(self._render_programs)
                self.ui(self.set_status, "Список программ готов.")
            except Exception as ex:
                self.ui(messagebox.showerror, APP_NAME, f"Не удалось получить список программ: {ex}")
            finally:
                self.ui(self._programs_done)
        threading.Thread(target=work, daemon=True).start()

    def _programs_done(self):
        self.p_loading = False
        self.p_pb.config(value=0)

    def _programs_ready(self, progs, stats):
        self.progs = progs
        self.p_loaded = True
        src = [f"Steam ({stats['steam']} игр)", f"история запусков Windows ({stats['userassist']})"]
        if stats["bam"]:
            src.append(f"BAM ({stats['bam']})")
        src.append(f"Prefetch ({stats['prefetch']})" if stats["prefetch"] else
                   "Prefetch недоступен — для точных дат запустите от администратора")
        if stats["atime"]:
            src.append("время доступа к файлам" + (f" (отброшено искажённых: {stats['atime_ignored']})"
                                                     if stats["atime_ignored"] else ""))
        self.p_src_text = "Источники: " + ", ".join(src) + "."
        self._render_programs()

    def _prog_days(self, p):
        return int((time.time() - p["last"]) // 86400) if p["last"] else None

    def _sort_programs(self, col):
        cur, rev = self.p_sort
        self.p_sort = (col, not rev if cur == col else col in ("days", "size", "#0") and col != "#0")
        self._render_programs()

    def _render_programs(self):
        if not hasattr(self, "ptree"):
            return
        sel_prog = None
        sel = self.ptree.selection()
        if sel and sel[0] in getattr(self, "p_rows", {}):
            sel_prog = self.p_rows[sel[0]]
        self.ptree.delete(*self.ptree.get_children())
        self.p_rows = {}
        flt = dict(self.P_FILTERS)[self.p_filter.get()]
        q = self.p_search.get().strip().lower()
        now = time.time()
        rows = []
        for p in self.progs:
            if p["system"] and not self.p_sys.get():
                continue
            if q and q not in p["name"].lower() and q not in p["publisher"].lower():
                continue
            days = self._prog_days(p)
            # недавно установленные не считаем «давно не используемыми»
            fresh = p["installed"] and now - p["installed"] < (flt or 0) * 86400
            if flt == -1 and days is not None:
                continue
            if flt and flt > 0 and (days is None or days < flt or fresh):
                continue
            rows.append((p, days))
        col, rev = self.p_sort
        keyf = {
            "#0": lambda r: r[0]["name"].lower(),
            "last": lambda r: r[0]["last"], "days": lambda r: (r[1] is not None, r[1] or 0),
            "size": lambda r: r[0]["size"], "installed": lambda r: r[0]["installed"],
            "publisher": lambda r: r[0]["publisher"].lower(), "source": lambda r: r[0]["source"],
        }[col]
        if col == "days":
            rows.sort(key=lambda r: (r[1] is None, -(r[1] or 0)) if rev else (r[1] is None, r[1] or 0))
        else:
            rows.sort(key=keyf, reverse=rev)
        total = 0
        counted = set()
        for idx, (p, days) in enumerate(rows):
            fk = p.get("folder_key") or id(p)
            if fk not in counted:
                counted.add(fk)
                total += p["size"]
            tag = ("sys",) if p["system"] else (("old",) if days is not None and days >= 180 else
                                                ("mid",) if days is not None and days >= 90 else
                                                ("muted",) if days is None else ())
            iid = f"p{idx}"
            self.ptree.insert("", "end", iid=iid, text=p["name"] + ("  [компонент]" if p["system"] else ""), values=(
                (safe_date(p["last"]) or "нет данных") if p["last"] else "нет данных",
                days if days is not None else "—",
                (human(p["size"]) if p["size"] else "—"),
                (safe_date(p["installed"]) or "—") if p["installed"] else "—",
                p["publisher"], p["source"]), tags=tag)
            self.p_rows[iid] = p
            if p is sel_prog:
                self.ptree.selection_set(iid)
                self.ptree.see(iid)
        info = f"Показано программ: {len(rows)} из {len(self.progs)}, общий размер ≈ {human(total)}.  "
        self.p_info.config(text=info + getattr(self, "p_src_text", ""))

    def _selected_program(self):
        sel = self.ptree.selection()
        return self.p_rows.get(sel[0]) if sel else None

    def _open_program_folder(self):
        p = self._selected_program()
        if not p:
            return
        if p["folder"] and os.path.isdir(p["folder"]):
            os.startfile(p["folder"])
        else:
            messagebox.showinfo(APP_NAME, "Папка программы не найдена в реестре.")

    def _uninstall_selected(self):
        p = self._selected_program()
        if not p:
            messagebox.showinfo(APP_NAME, "Выберите программу в списке.")
            return
        days = self._prog_days(p)
        when = f"последний запуск: {days} дн. назад" if days is not None else "данных о запуске нет"
        warn = ""
        if p["system"]:
            warn = ("\n\n⚠ Это системный компонент или библиотека. Его могут использовать другие программы и игры "
                    "(например, Visual C++ или Java нужны играм и Minecraft). Удаляйте, только если уверены!")
        if not messagebox.askyesno(APP_NAME, f"Удалить «{p['name']}»?\n\n{when}, размер: "
                                             f"{human(p['size']) if p['size'] else 'неизвестен'}\n"
                                             f"Папка: {p['folder'] or '—'}{warn}\n\n"
                                             "Запустится деинсталлятор самой программы — следуйте его шагам.",
                                   icon="warning" if p["system"] else "question"):
            return
        try:
            ok = run_uninstaller(p["uninstall"])
        except OSError as ex:
            messagebox.showerror(APP_NAME, f"Не удалось запустить деинсталлятор:\n{ex}\n\n"
                                           "Попробуйте удалить через «Приложения Windows».")
            return
        if ok:
            self.set_status(f"Запущен деинсталлятор «{p['name']}». После завершения нажмите «Обновить».")
        else:
            messagebox.showwarning(APP_NAME, "Запуск деинсталлятора отменён.")

    # ═════════════════════ вкладка «Инструменты» ═════════════════════
    def _tab_tools(self):
        tab = ttk.Frame(self.nb, padding=16)
        self.nb.add(tab, text="  Инструменты  ")

        def row(title, desc, btn, cmd, style="TButton"):
            card = ttk.Frame(tab, style="Card.TFrame", padding=14)
            card.pack(fill="x", pady=5)
            txt = ttk.Frame(card, style="Card.TFrame")
            txt.pack(side="left", fill="x", expand=True)
            ttk.Label(txt, text=title, style="Card.TLabel", font=("Segoe UI Semibold", 11)).pack(anchor="w")
            ttk.Label(txt, text=desc, style="CardMuted.TLabel", wraplength=820, justify="left").pack(anchor="w")
            ttk.Button(card, text=btn, command=cmd, style=style).pack(side="right")

        adm = "✔ Программа запущена с правами администратора." if is_admin() else \
            "Нужно для очистки системных папок (Windows\\Temp, обновления)."
        row("Права администратора", adm, "Перезапустить как админ", self._relaunch,
            "Accent.TButton" if not is_admin() else "TButton")
        row("Ярлык на рабочем столе", "Создаёт ярлык «Smart Cleaner» на рабочем столе для быстрого запуска.",
            "Создать ярлык", self._make_shortcut)
        hib = os.path.exists("C:\\hiberfil.sys")
        row("Отключить гибернацию", ("Удалит файл hiberfil.sys" +
            (f" ({human(os.path.getsize('C:/hiberfil.sys'))})" if hib else "") +
            ". Пропадёт режим «Гибернация» и быстрый запуск. Вернуть: powercfg -h on"),
            "Отключить", lambda: self._confirm_cmd("powercfg -h off", "Отключить гибернацию?"))
        row("Очистка компонентов Windows (DISM)",
            "Удаляет старые версии системных файлов после обновлений. Безопасно, занимает 5–20 минут.",
            "Запустить", lambda: self._confirm_cmd(
                "Dism.exe /Online /Cleanup-Image /StartComponentCleanup", "Запустить очистку компонентов Windows?"))
        row("Стандартная «Очистка диска» Windows",
            "Встроенная утилита. В ней можно удалить Windows.old и старые обновления (кнопка «Очистить системные файлы»).",
            "Открыть", lambda: subprocess.Popen("cleanmgr.exe"))
        row("Удаление программ и игр",
            "Самый большой выигрыш места — удалить то, чем не пользуетесь.",
            "Открыть", lambda: os.startfile("ms-settings:appsfeatures"))
        row("Контроль памяти Windows",
            "Автоматическая очистка временных файлов и корзины по расписанию.",
            "Открыть", lambda: os.startfile("ms-settings:storagesense"))
        ttk.Label(tab, text=f"{APP_NAME} {APP_VER}  ·  Удаляются только кэши и выбранные вами файлы. "
                            "Системные папки защищены.", style="Muted.TLabel").pack(anchor="w", pady=(14, 0))

    def _make_shortcut(self):
        try:
            lnk = create_desktop_shortcut()
            messagebox.showinfo(APP_NAME, f"Ярлык создан:\n{lnk}")
        except Exception as ex:
            messagebox.showerror(APP_NAME, f"Не удалось создать ярлык: {ex}")

    def _relaunch(self):
        if is_admin():
            messagebox.showinfo(APP_NAME, "Уже запущено с правами администратора.")
            return
        if relaunch_as_admin():
            self.destroy()

    def _confirm_cmd(self, cmd, question):
        if messagebox.askyesno(APP_NAME, f"{question}\n\nКоманда:  {cmd}\n\nОткроется окно консоли с правами администратора."):
            if not run_elevated_console(cmd):
                messagebox.showwarning(APP_NAME, "Запуск отменён.")


def main():
    if sys.platform != "win32":
        sys.exit("Smart Cleaner работает только в Windows.")
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(1)
    except Exception:
        pass
    try:
        ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID("SmartCleaner.App")
    except Exception:
        pass
    App().mainloop()


if __name__ == "__main__":
    main()
