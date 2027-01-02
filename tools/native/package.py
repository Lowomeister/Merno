# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright © 2026 Merno contributors
"""Build an installed kit. Uses a local verified Zig compiler; never publishes or signs a release."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "obj" / "installed-kit"
PAYLOAD = OUT / "payload"
# ровно та версия, которую скачивает и проверяет get-zig.py
ZIG = next((ROOT / "obj" / "native-tools").glob("zig-*-windows-0.15.2/zig.exe"), None)
VERSION = re.search(r'const string Version = "([\d.]+)"', (ROOT / "App.xaml.cs").read_text(encoding="utf-8-sig")).group(1)
# Этапы сборки:
#   binaries  — программа (obj/installed-kit/payload) и запускатель (obj/installed-kit/Merno.exe)
#   installer — установщик Inno и комплект обновления из собранных файлов
#   без аргумента — оба подряд (локальная сборка)
STAGE = sys.argv[1] if len(sys.argv) > 1 else "all"
if STAGE not in ("all", "binaries", "installer"):
    raise SystemExit("Этап: binaries, installer или без аргумента")
licenses = PAYLOAD / "licenses"
if STAGE in ("all", "binaries"):
    if not ZIG:
        raise SystemExit("Нет компилятора Zig 0.15.2 в obj/native-tools: сначала запустите python tools/native/get-zig.py")
    OUT.mkdir(parents=True, exist_ok=True)
    shutil.rmtree(PAYLOAD, ignore_errors=True)   # без остатков прежней раскладки (отдельных DLL)
    subprocess.run(["dotnet", "publish", str(ROOT / "Merno.csproj"), "-c", "Release", "--no-restore", "-o", str(PAYLOAD),
                    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=false", "-p:UseSharedCompilation=false"], check=True)
    # Сборки .NET (в том числе Merno.dll) — внутри Merno.exe, а не отдельными файлами: «Интеллектуальное управление
    # приложениями» Windows 11 блокирует неподписанные DLL. Нативные библиотеки (подписаны Microsoft) лежат рядом и
    # никуда не распаковываются.
    licenses.mkdir(exist_ok=True)
    for source, name in [(ROOT / "LICENSE.txt", "Merno-LICENSE.txt"),
                         (ROOT / "Assets/Fonts/OFL.txt", "Onest-OFL.txt"),
                         (ZIG.parent / "LICENSE", "Zig-LICENSE.txt"),
                         (ZIG.parent / "lib/libc/mingw/COPYING", "MinGW-COPYING.txt"),
                         (ROOT / "THIRD-PARTY-NOTICES.md", "THIRD-PARTY-NOTICES.md")]:
        shutil.copyfile(source, licenses / name)
    assets = json.loads((ROOT / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
    for framework in assets["project"]["frameworks"].values():
        for dependency in framework.get("downloadDependencies", []):
            if dependency["name"].startswith(("Microsoft.NETCore.App.Runtime.", "Microsoft.WindowsDesktop.App.Runtime.")):
                version = dependency["version"].strip("[]").split(",")[0].strip()
                assets["libraries"][dependency["name"] + "/" + version] = {
                    "type": "package", "path": dependency["name"].lower() + "/" + version}
    def package_dir(details):
        return next((Path(f) / details["path"] for f in assets["packageFolders"] if (Path(f) / details["path"]).is_dir()), None)
    def source_commit(folder):
        # репозиторий и коммит, из которых собран пакет (из .nuspec)
        spec = next(folder.glob("*.nuspec")).read_text(encoding="utf-8-sig")
        found = re.search(r'<repository type="git" url="([^"]+)" commit="([0-9a-f]{40})"', spec)
        return (found.groups() if found else None), spec
    runtime_key = next(k for k in assets["libraries"] if k.startswith("Microsoft.NETCore.App.Runtime."))
    runtime_dir = package_dir(assets["libraries"][runtime_key])
    components = []
    for library, details in assets["libraries"].items():
        if details.get("type") != "package":
            continue
        copied = []
        package = package_dir(details)
        if package:
            for source in package.iterdir():
                if source.is_file() and re.fullmatch(r"(?:LICENSE|THIRD-PARTY-NOTICES)(?:\.[A-Za-z]+)?", source.name, re.IGNORECASE):
                    name = library.replace("/", "-") + "-" + source.name
                    shutil.copyfile(source, licenses / name)
                    copied.append(name)
        if package and not any(re.search(r"-LICENSE(?:\.|$)", name, re.IGNORECASE) for name in copied):
            # пакеты .NET 10 (например, System.Management) указывают MIT только строкой в .nuspec, без файла.
            # Если пакет из того же репозитория dotnet/dotnet и под MIT, берём текст MIT из runtime
            # (точные patch-коммиты SDK и NuGet-пакета могут отличаться при rollForward: latestPatch).
            origin, spec = source_commit(package)
            runtime_origin, _ = source_commit(runtime_dir)
            if '<license type="expression">MIT</license>' in spec and origin and runtime_origin and origin[0] == runtime_origin[0]:
                name = library.replace("/", "-") + "-LICENSE.TXT"
                shutil.copyfile(runtime_dir / "LICENSE.TXT", licenses / name)
                copied.append(name)
        if not any(re.search(r"-LICENSE(?:\.|$)", name, re.IGNORECASE) for name in copied):
            raise SystemExit("Нет файла лицензии у пакета: " + library)
        components.append({"component": library, "notices": sorted(copied)})
    desktop_versions = {key.split("/", 1)[1] for key in assets["libraries"] if key.startswith("Microsoft.WindowsDesktop.App.Runtime.")}
    upstream = json.loads((ROOT / "docs/licenses/upstream.json").read_text(encoding="utf-8"))
    if not desktop_versions or any(item["runtime_version"] not in desktop_versions for item in upstream) or len(upstream) != 2:
        raise SystemExit("Версия WindowsDesktop runtime не совпадает с docs/licenses/upstream.json: "
                         "поставьте SDK из global.json или обновите уведомления WPF/Windows Forms.")
    for item in upstream:
        source = ROOT / "docs/licenses" / item["file"]
        if hashlib.sha256(source.read_bytes()).hexdigest() != item["sha256"]:
            raise SystemExit("Файл уведомлений изменён (не совпадает SHA-256): " + item["file"])
        shutil.copyfile(source, licenses / source.name)
    components.append({"component": "WindowsDesktop upstream notices", "sources": upstream})
    (licenses / "COMPONENTS.json").write_text(json.dumps(components, indent=2) + "\n", encoding="utf-8")
    SOURCE = ROOT / "tools" / "native" / "host.c"
    def compile_native(output, *extra):
        environment = dict(os.environ, ZIG_GLOBAL_CACHE_DIR=str(ROOT / "obj" / "zig-cache"), ZIG_LOCAL_CACHE_DIR=str(ROOT / "obj" / "zig-local-cache"))
        subprocess.run([str(ZIG), "cc", "-target", "x86_64-windows-gnu", "-O2", "-municode", "-Wl,--subsystem,windows", "-static", str(SOURCE),
                        "-I", str(OUT), "-o", str(output), "-ladvapi32", "-lshell32", "-lole32", "-luser32", *extra], check=True, env=environment)
    # значок и сведения о версии: без них Windows не покажет продукт и издателя
    parts = (VERSION.split(".") + ["0", "0", "0", "0"])[:4]
    (OUT / "launcher.rc").write_text("\n".join([
        "// Merno native launcher resources (UTF-8)",
        "#pragma code_page(65001)",
        '1 ICON "' + (ROOT / "Assets/app.ico").as_posix() + '"',
        "1 VERSIONINFO",
        "FILEVERSION " + ",".join(parts),
        "PRODUCTVERSION " + ",".join(parts),
        "FILEOS 0x40004",
        "FILETYPE 0x1",
        "BEGIN",
        '  BLOCK "StringFileInfo"',
        "  BEGIN",
        '    BLOCK "041904B0"',
        "    BEGIN",
        '      VALUE "CompanyName", "Merno contributors"',
        '      VALUE "FileDescription", "Merno"',
        '      VALUE "FileVersion", "' + VERSION + '"',
        '      VALUE "InternalName", "Merno"',
        '      VALUE "LegalCopyright", "Copyright © 2026 Merno contributors"',
        '      VALUE "OriginalFilename", "Merno.exe"',
        '      VALUE "ProductName", "Merno"',
        '      VALUE "ProductVersion", "' + VERSION + '"',
        "    END",
        "  END",
        '  BLOCK "VarFileInfo"',
        "  BEGIN",
        '    VALUE "Translation", 0x419, 1200',
        "  END",
        "END",
        ""]), encoding="utf-8")
    subprocess.run([str(ZIG), "rc", "/fo", str(OUT / "launcher.res"), str(OUT / "launcher.rc")], check=True,
                   env=dict(os.environ, ZIG_GLOBAL_CACHE_DIR=str(ROOT / "obj" / "zig-cache"), ZIG_LOCAL_CACHE_DIR=str(ROOT / "obj" / "zig-local-cache")))
    compile_native(OUT / "Merno.exe", str(OUT / "launcher.res"))
    records = []
    for file in sorted(PAYLOAD.rglob("*")):
        if not file.is_file():
            continue
        name = file.relative_to(PAYLOAD).as_posix()
        if not re.fullmatch(r"[A-Za-z0-9_. /-]+", name) or any(p in (".", "..") for p in name.split("/")):
            raise SystemExit("Недопустимое имя файла в комплекте: " + name)
        digest = hashlib.sha256(file.read_bytes()).digest()
        escaped = name.replace("/", "\\\\")
        records.append('{L"' + escaped + '",{' + ",".join(str(x) for x in digest) + "}}")
    (OUT / "payload.h").write_text(
        'static const struct {const wchar_t *path;unsigned char hash[32];} payload_files[]={\n' + ",\n".join(records) +
        '\n};\n#define PAYLOAD_COUNT (sizeof payload_files/sizeof payload_files[0])\n', encoding="ascii")
    # проверочная сборка для smoke.py: сверяет файлы комплекта с хешами (в выпуск не входит)
    compile_native(OUT / "Merno.Setup.Test.exe", "-DPACKAGE_CHECK")
if STAGE in ("all", "installer"):
    # Полноценный установщик — Inno Setup (tools/installer/Merno.iss). Имя Merno.Setup.exe внутри комплекта
    # обновления не менять: Core/Updater.cs (ExtractKit) ищет именно его и запускает с --wait-pid.
    (OUT / "current.txt").write_bytes(VERSION.encode("ascii"))
    # Export RSA public key from Core/UpdateKey.cs as Win32 BCRYPT_RSAPUBLIC_BLOB for Merno.iss
    # (kept outside payload/ so it is never copied into {app}\versions\ or hashed by host.c).
    update_key_cs = (ROOT / "Core" / "UpdateKey.cs").read_text(encoding="utf-8-sig")
    mod_match = re.search(r"<Modulus>([A-Za-z0-9+/=]+)</Modulus>", update_key_cs)
    exp_match = re.search(r"<Exponent>([A-Za-z0-9+/=]+)</Exponent>", update_key_cs)
    if not mod_match or not exp_match:
        raise SystemExit("Не найден открытый ключ в Core/UpdateKey.cs")
    modulus = base64.b64decode(mod_match.group(1), validate=True)
    exponent = base64.b64decode(exp_match.group(1), validate=True)
    if len(modulus) < 256 or len(modulus) % 8 != 0 or not exponent:
        raise SystemExit("Некорректный открытый ключ в Core/UpdateKey.cs")
    # BCRYPT_RSAKEY_BLOB (LE): Magic='RSA1' (0x31415352), BitLength, cbPublicExp, cbModulus, cbPrime1=0, cbPrime2=0,
    # immediately followed by big-endian PublicExponent and big-endian Modulus.
    pubkey_blob = struct.pack("<6I", 0x31415352, len(modulus) * 8, len(exponent), len(modulus), 0, 0) + exponent + modulus
    (OUT / "update-pubkey.bin").write_bytes(pubkey_blob)
    ISCC = next((p for p in (Path(os.environ.get("ProgramFiles", "")) / "Inno Setup 7/ISCC.exe",
                             Path(os.environ.get("LOCALAPPDATA", "")) / "Programs/Inno Setup 7/ISCC.exe",
                             Path(os.environ.get("ProgramFiles(x86)", "")) / "Inno Setup 7/ISCC.exe",
                             Path(os.environ.get("LOCALAPPDATA", "")) / "Programs/Inno Setup 6/ISCC.exe",
                             Path(os.environ.get("ProgramFiles(x86)", "")) / "Inno Setup 6/ISCC.exe",
                             Path(os.environ.get("ProgramFiles", "")) / "Inno Setup 6/ISCC.exe") if p.is_file()), None)
    if not ISCC:
        raise SystemExit("Inno Setup 7 не найден. Установите: winget install JRSoftware.InnoSetup.7")
    (OUT / "Merno.Setup.exe").unlink(missing_ok=True)
    subprocess.run([str(ISCC), "/Q", "/DMernoVer=" + VERSION, "/DKit=" + str(OUT), "/DRoot=" + str(ROOT), "/O" + str(OUT),
                    str(ROOT / "tools" / "installer" / "Merno.iss")], check=True)
    dist = ROOT / "dist"
    dist.mkdir(exist_ok=True)
    # портативной сборки больше нет: старый архив из прошлых сборок не должен попасть в выпуск
    (dist / "Merno-Portable.zip").unlink(missing_ok=True)
    shutil.copyfile(OUT / "Merno.Setup.exe", dist / "Merno-Setup.exe")
    # комплект для обновления по воздуху: подписывается tools/release.ps1
    distribution = dist / "Merno-Setup.zip"
    with zipfile.ZipFile(distribution, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.write(OUT / "Merno.Setup.exe", "Merno.Setup.exe")
    print("Installer:", dist / "Merno-Setup.exe", "update kit:", distribution, "version:", VERSION)
