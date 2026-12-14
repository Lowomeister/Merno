; SPDX-License-Identifier: GPL-3.0-or-later
; Copyright © 2026 Merno contributors
; Установщик Merno (Inno Setup 7). Собирает tools/native/package.py:
;   ISCC.exe /DMernoVer=1.0.0/DKit=<obj\installed-kit> /DRoot=<папка проекта> /O<куда> tools\installer\Merno.iss
; Раскладка (её проверяет запускатель tools/native/host.c, папку менять нельзя):
;   C:\Program Files\Merno\Merno.exe            запускатель (со значком Merno)
;   C:\Program Files\Merno\current.txt          выбранная версия
;   C:\Program Files\Merno\versions\<версия>\   файлы программы; прежние версии удаляются после успешной установки
; Обновление по воздуху запускает этот же установщик с /SILENT и --wait-pid <PID> (Core/Updater.cs, Apply).
; Не встало, тогда установщик говорит об этом и снова открывает прежнюю версию (ReturnOldMerno).

#ifndef MernoVer
  #error Нужен /DMernoVer=<версия>
#endif

[Setup]
AppId={{7E0B3C5A-4F7D-4C1E-9A39-5B2D6E8F1A40}
AppName=Merno
AppVersion={#MernoVer}
AppVerName=Merno {#MernoVer}
AppPublisher=Merno contributors
AppCopyright=Copyright © 2026 Merno contributors
VersionInfoVersion={#MernoVer}
VersionInfoDescription=Установка Merno
DefaultDirName={autopf}\Merno
DisableDirPage=no
AppendDefaultDirName=yes
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableWelcomePage=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile={#Root}\Assets\app.ico
UninstallDisplayIcon={app}\Merno.exe,0
UninstallDisplayName=Merno
; GPL не требует согласия для использования, поэтому не «Принять лицензию», а короткая справка по-русски.
; Полный текст GPL ставится в licenses и открывается в Merno («Настройки» → «Текст лицензии»).
InfoBeforeFile={#Root}\tools\installer\info-ru.txt
OutputBaseFilename=Merno.Setup
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
; стандартные заголовки Inno с тире; у нас без тире и без слова «деинсталляция»
ru.SetupWindowTitle=Установка %1
ru.UninstallAppFullTitle=Удаление %1

[CustomMessages]
ru.DesktopIcon=Ярлык на рабочем столе
ru.LaunchMerno=Запустить Merno
ru.MernoRunning=Merno сейчас открыт. Закройте его (в том числе значок в трее) и нажмите «Повтор».
ru.UpdateWaiting=Обновление ждёт, пока закроется Merno. Если Merno открыт, закройте его (в том числе значок в трее) и нажмите «Повтор». Если нажать «Отмена», останется прежняя версия.
ru.UpdateFailed=Обновление Merno не установилось. Прежняя версия осталась, обновить можно позже.
ru.DirInvalidDrive=Выберите папку на локальном диске (не корень диска, не съёмный и не сетевой диск).
ru.DirInvalidSystem=Нельзя устанавливать Merno прямо в системную папку Windows. Выберите отдельную подпапку, например D:\Programs\Merno.
ru.DirInvalidLink=Выбранная папка или путь к ней содержит символьную ссылку. Выберите обычную локальную папку.
ru.LegacyMigrate=Merno установлен по старому пути (%1). Чтобы выбрать папку установки, прежняя версия будет заменена новой.%n%nПерейти к выбору папки установки?

[Tasks]
; при обновлении по воздуху ярлык на рабочем столе не появляется сам (кто ставил его раньше, у того он остаётся)
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Check: NotAutoUpdate

[InstallDelete]
; прежние запускатели после замены (занятый останется до следующего раза)
Type: files; Name: "{app}\Merno.exe.old*"

[Files]
; порядок важен: сначала программа, потом запускатель, current.txt последним.
; Прервётся установка, и current.txt останется указывать на прежнюю целую версию.
Source: "{#Kit}\payload\*"; DestDir: "{app}\versions\{#MernoVer}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Kit}\Merno.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Kit}\current.txt"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Путь установки для запускателя (host.c), автообновления и автозапуска. Удаляется при деинсталляции, только если всё ещё указывает на {app}.
Root: HKLM64; Subkey: "SOFTWARE\Merno"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"

[Icons]
Name: "{autoprograms}\Merno"; Filename: "{app}\Merno.exe"
Name: "{autodesktop}\Merno"; Filename: "{app}\Merno.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Merno.exe"; Description: "{cm:LaunchMerno}"; Flags: postinstall nowait skipifsilent; Check: NotAutoUpdate
; после обновления по воздуху (и тихой установки) Merno открывается сам
Filename: "{app}\Merno.exe"; Flags: nowait; Check: OpenWithoutAsking

[UninstallRun]
; автозапуск Merno (задача планировщика, Core/Autostart.cs)
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN Merno /F"; Flags: runhidden; RunOnceId: "MernoAutostart"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
const
  MernoMutex = 'Local\Merno.SingleInstance';
  MernoRegKey = 'SOFTWARE\Merno';
  MernoRegVal = 'InstallDir';
  DRIVE_FIXED = 3;
  MERNO_FILE_ATTRIBUTE_REPARSE_POINT = $0400;
  INVALID_FILE_ATTRIBUTES = $FFFFFFFF;

var
  Launcher, LauncherOld: String;
  LauncherMoved: Boolean;
  PrevInstallDir, MigrateFromDir: String;
  { InstallDone: файлы новой версии на месте (ssPostInstall). Relaunched: прежнюю Merno уже открывали. }
  InstallDone, Relaunched: Boolean;

function MessageBoxW(hWnd: Integer; lpText, lpCaption: String; uType: Cardinal): Integer;
  external 'MessageBoxW@user32.dll stdcall';
function OpenProcess(dwDesiredAccess: Cardinal; bInheritHandle: Boolean; dwProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(hHandle: THandle; dwMilliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function GetDriveTypeW(lpRootPathName: String): Cardinal;
  external 'GetDriveTypeW@kernel32.dll stdcall';
function GetFileAttributesW(lpFileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

{ Окно поверх всех: установщик обновления запускается в фоне и ждёт до минуты, за это время Windows
  перестаёт пускать его окна вперёд, и обычный MsgBox остаётся за другими окнами.
  MB_TOPMOST $40000, MB_SETFOREGROUND $10000, MB_ICONWARNING $30. /SUPPRESSMSGBOXES это окно не глушит. }
function TopMsg(const Text: String; Buttons: Cardinal): Integer;
begin
  Log('Message box (top): ' + Text);
  Result := MessageBoxW(0, Text, 'Merno', Buttons or $30 or $10000 or $40000);
  Log('Message box result: ' + IntToStr(Result));
end;

function HasParam(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then Result := True;
end;

{ Обновление по воздуху: Merno запускает установщик с --wait-pid <PID> (Core/Updater.cs, Apply). }
function IsAutoUpdate(): Boolean;
begin
  Result := HasParam('--wait-pid');
end;

function NotAutoUpdate(): Boolean;
begin
  Result := not IsAutoUpdate();
end;

function OpenWithoutAsking(): Boolean;
begin
  Result := WizardSilent() or IsAutoUpdate();
end;

{ Value following a named CLI switch, or '' if absent. }
function ParamValue(const Name: String): String;
var
  I: Integer;
begin
  Result := '';
  for I := 1 to ParamCount - 1 do
    if CompareText(ParamStr(I), Name) = 0 then
    begin
      Result := ParamStr(I + 1);
      exit;
    end;
end;

{ Reads HKLM\SOFTWARE\Merno\InstallDir (64-bit view); '' if missing. }
function ReadInstalledDir(): String;
var
  S: String;
begin
  Result := '';
  if RegQueryStringValue(HKLM64, MernoRegKey, MernoRegVal, S) then
    Result := RemoveBackslashUnlessRoot(Trim(S));
end;

{ PID прежней копии из --wait-pid <PID>; 0, если не задан. }
function WaitPid(): Integer;
begin
  Result := StrToIntDef(ParamValue('--wait-pid'), 0);
end;

{ Validates a user-selected installation directory: local fixed drive, not drive root,
  not system root, and no reparse points on any existing component. }
function ValidateInstallDir(const RawDir: String; var ErrorMsg: String): Boolean;
var
  Dir, Cur, WinDir, UsersDir, ProfileDir, PfDir, Pf86Dir, PdDir: String;
  Attr: Cardinal;
begin
  Result := False;
  Dir := RemoveBackslashUnlessRoot(Trim(RawDir));
  if (Length(Dir) <= 3) or (Pos('\\', Dir) = 1) or (Dir[2] <> ':') or (Dir[3] <> '\') then
  begin
    ErrorMsg := CustomMessage('DirInvalidDrive');
    exit;
  end;
  if GetDriveTypeW(Copy(Dir, 1, 3)) <> DRIVE_FIXED then
  begin
    ErrorMsg := CustomMessage('DirInvalidDrive');
    exit;
  end;

  WinDir := RemoveBackslashUnlessRoot(ExpandConstant('{win}'));
  PfDir := RemoveBackslashUnlessRoot(ExpandConstant('{commonpf64}'));
  Pf86Dir := RemoveBackslashUnlessRoot(ExpandConstant('{commonpf32}'));
  PdDir := RemoveBackslashUnlessRoot(ExpandConstant('{commonappdata}'));
  ProfileDir := RemoveBackslashUnlessRoot(GetEnv('USERPROFILE'));
  UsersDir := '';
  if Length(ProfileDir) > 3 then
    UsersDir := RemoveBackslashUnlessRoot(ExtractFileDir(ProfileDir));

  if (CompareText(Dir, WinDir) = 0) or
     (CompareText(Copy(Dir, 1, Length(WinDir) + 1), WinDir + '\') = 0) or
     (CompareText(Dir, PfDir) = 0) or
     (CompareText(Dir, Pf86Dir) = 0) or
     (CompareText(Dir, PdDir) = 0) or
     ((UsersDir <> '') and (CompareText(Dir, UsersDir) = 0)) or
     ((ProfileDir <> '') and (CompareText(Dir, ProfileDir) = 0)) then
  begin
    ErrorMsg := CustomMessage('DirInvalidSystem');
    exit;
  end;

  Cur := Dir;
  while Length(Cur) > 3 do
  begin
    Attr := GetFileAttributesW(Cur);
    if (Attr <> INVALID_FILE_ATTRIBUTES) and ((Attr and MERNO_FILE_ATTRIBUTE_REPARSE_POINT) <> 0) then
    begin
      ErrorMsg := CustomMessage('DirInvalidLink');
      exit;
    end;
    Cur := RemoveBackslashUnlessRoot(ExtractFileDir(Cur));
  end;

  Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Err: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if not ValidateInstallDir(WizardDirValue, Err) then
    begin
      TopMsg(Err, MB_OK);
      Result := False;
    end;
  end;
end;

{ True if the process passed via --wait-pid is still running. }
function IsWaitPidRunning(): Boolean;
var
  Pid: Integer;
  H: THandle;
begin
  Result := False;
  Pid := WaitPid();
  if Pid <= 0 then exit;
  { SYNCHRONIZE = $00100000, WAIT_TIMEOUT = $00000102 }
  H := OpenProcess($00100000, False, Pid);
  if H <> 0 then
  begin
    try
      Result := WaitForSingleObject(H, 0) = $00000102;
    finally
      CloseHandle(H);
    end;
  end;
end;

{ True if Merno is running (either companion Local mutex is held or --wait-pid process is still alive). }
function IsMernoRunning(): Boolean;
begin
  Result := CheckForMutexes(MernoMutex) or IsWaitPidRunning();
end;

{ Ждём, пока Merno отпустит мьютекс и завершит процесс --wait-pid, не дольше Tries раз по 0,5 с. True: Merno закрылся. }
function MernoClosedWithin(Tries: Integer): Boolean;
var
  I: Integer;
begin
  I := 0;
  while IsMernoRunning() and (I < Tries) do
  begin
    Sleep(500);
    I := I + 1;
  end;
  Result := not IsMernoRunning();
end;

{ Прежняя копия так и не закрылась после «Обновить». Окна и значка в трее у неё уже нет, сам человек её
  не закроет. Закрываем именно её: тот же PID и имя Merno.exe (так же Program.cs поступает при --updated). }
procedure CloseStuckMerno(Pid: Integer);
var
  Code: Integer;
begin
  if Pid <= 0 then exit;
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /FI "PID eq ' + IntToStr(Pid) + '" /FI "IMAGENAME eq Merno.exe"',
       ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ Ждём, пока Merno закроется. Тихая установка без --wait-pid: без вопросов, не закрылся, значит отказ.
  Обновление по воздуху: ждём минуту, подвисшую прежнюю копию закрываем сами, а если Merno всё равно
  открыт, спрашиваем и в тихом режиме (TopMsg не глушится /SUPPRESSMSGBOXES). Иначе обновление
  срывалось молча, и человек оставался без Merno. }
function WaitMernoClosed(Silent: Boolean): Boolean;
var
  Question: String;
begin
  Question := CustomMessage('MernoRunning');
  if IsAutoUpdate() then
  begin
    Question := CustomMessage('UpdateWaiting');
    if not MernoClosedWithin(120) then
    begin
      CloseStuckMerno(WaitPid());
      MernoClosedWithin(20);
    end;
    { запускатель выходит сразу после программы: даём ему эти миллисекунды }
    Sleep(500);
  end;
  while IsMernoRunning() do
  begin
    if Silent and not IsAutoUpdate() then begin Result := False; exit; end;
    if TopMsg(Question, MB_RETRYCANCEL) = IDCANCEL then begin Result := False; exit; end;
  end;
  Result := True;
end;

{ Обновление по воздуху не встало, а прежняя Merno уже закрылась: открываем её снова, иначе человек
  останется без программы. Берём InstallDir из реестра (или MigrateFromDir / Program Files\Merno). }
procedure ReturnOldMerno(Explain: Boolean);
var
  Dir, Exe: String;
  Code: Integer;
begin
  if Relaunched then exit;
  Relaunched := True;
  if Explain then TopMsg(CustomMessage('UpdateFailed'), MB_OK);
  if IsMernoRunning() then exit;   { Merno уже открыт: второй запуск только покажет его окно }
  Dir := ReadInstalledDir();
  if Dir = '' then Dir := MigrateFromDir;
  if Dir = '' then
  begin
    try
      Dir := ExpandConstant('{commonpf64}\Merno');
    except
      Dir := '';
    end;
  end;
  Exe := '';
  if Dir <> '' then Exe := RemoveBackslashUnlessRoot(Dir) + '\Merno.exe';
  if (Exe <> '') and FileExists(Exe) then Exec(Exe, '', ExtractFileDir(Exe), SW_SHOWNORMAL, ewNoWait, Code);
end;

{ Applies Program-Files-equivalent protected ACL on the installation directory (language-independent SIDs):
  owner Administrators, inheritance disabled, SYSTEM & Administrators FullControl, Users ReadAndExecute,
  OWNER RIGHTS ReadPermissions. }
procedure ProtectInstallDir(const Dir: String);
var
  Code: Integer;
  Icacls: String;
begin
  Icacls := ExpandConstant('{sys}\icacls.exe');
  Exec(Icacls, '"' + Dir + '" /setowner *S-1-5-32-544 /T /C /Q',
       ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
  Log('ProtectInstallDir setowner exit=' + IntToStr(Code));
  Exec(Icacls, '"' + Dir + '" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F /grant:r *S-1-5-32-544:(OI)(CI)F /grant:r *S-1-5-32-545:(OI)(CI)RX /grant:r *S-1-3-4:(OI)(CI)(RC) /C /Q',
       ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
  Log('ProtectInstallDir root acl exit=' + IntToStr(Code));
  Exec(Icacls, '"' + Dir + '\*" /reset /T /C /Q',
       ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
  Log('ProtectInstallDir reset children exit=' + IntToStr(Code));
end;

{ Removes previous installation directory after relocating to a new path and updates the Merno autostart task if present. }
procedure CleanupOldInstallDir();
var
  OldDir, NewDir, LegacyDir, Schtasks: String;
  Code: Integer;
begin
  NewDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  LegacyDir := RemoveBackslashUnlessRoot(ExpandConstant('{commonpf64}\Merno'));
  OldDir := MigrateFromDir;
  if OldDir = '' then OldDir := PrevInstallDir;
  if (OldDir = '') and DirExists(LegacyDir) then OldDir := LegacyDir;
  OldDir := RemoveBackslashUnlessRoot(Trim(OldDir));
  if (OldDir = '') or (CompareText(OldDir, NewDir) = 0) then exit;

  if FileExists(OldDir + '\Merno.exe') or FileExists(OldDir + '\current.txt') then
    DelTree(OldDir, True, True, True);

  Schtasks := ExpandConstant('{sys}\schtasks.exe');
  if Exec(Schtasks, '/Query /TN Merno', ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    Exec(Schtasks, '/Change /TN Merno /TR "\"' + NewDir + '\Merno.exe\" --tray"',
         ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ Прежние версии удаляем только после успешной установки новой. }
procedure RemoveOldVersions();
var
  FindRec: TFindRec;
  Dir: String;
begin
  Dir := ExpandConstant('{app}\versions');
  if FindFirst(Dir + '\*', FindRec) then
  try
    repeat
      if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (FindRec.Name <> '.') and (FindRec.Name <> '..') and
         (CompareText(FindRec.Name, '{#MernoVer}') <> 0) then
        DelTree(Dir + '\' + FindRec.Name, True, True, True);
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    { Работающий exe нельзя перезаписать, но можно переименовать. Так замена запускателя не упрётся
      в копию, которая ещё закрывается. }
    Launcher := ExpandConstant('{app}\Merno.exe');
    LauncherOld := Launcher + '.old';
    LauncherMoved := False;
    if FileExists(Launcher) then
    begin
      { прежний .old ещё занят (две установки подряд): берём другое имя }
      if FileExists(LauncherOld) and not DeleteFile(LauncherOld) then
        LauncherOld := Launcher + '.old-' + GetDateTimeString('yyyymmddhhnnss', #0, #0);
      LauncherMoved := RenameFile(Launcher, LauncherOld);
    end;
  end
  else if CurStep = ssPostInstall then
  begin
    InstallDone := True;
    RemoveOldVersions();
    if LauncherMoved then DeleteFile(LauncherOld);
    LauncherMoved := False;
    ProtectInstallDir(RemoveBackslashUnlessRoot(ExpandConstant('{app}')));
    CleanupOldInstallDir();
  end;
end;

{ Если откат установки удалил current.txt, а версия на диске одна, указываем на неё:
  иначе запускатель не найдёт установленную версию. }
procedure RestoreCurrentVersion();
var
  FindRec: TFindRec;
  Current, Found: String;
  Count: Integer;
begin
  Current := ExpandConstant('{app}\current.txt');
  if FileExists(Current) or not DirExists(ExpandConstant('{app}\versions')) then exit;
  Count := 0;
  if FindFirst(ExpandConstant('{app}\versions\*'), FindRec) then
  try
    repeat
      if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (FindRec.Name <> '.') and (FindRec.Name <> '..') then
      begin
        Found := FindRec.Name;
        Count := Count + 1;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
  if Count = 1 then SaveStringToFile(Current, Found, False);
end;

procedure InitializeWizard();
begin
  if IsAutoUpdate() and (PrevInstallDir <> '') then
    WizardForm.DirEdit.Text := PrevInstallDir;
end;

procedure DeinitializeSetup();
begin
  if Launcher <> '' then   { дело дошло до установки }
  begin
    { установка прервалась после переименования: возвращаем прежний запускатель }
    if LauncherMoved and not FileExists(Launcher) and FileExists(LauncherOld) then
      RenameFile(LauncherOld, Launcher);
    RestoreCurrentVersion();
  end;
  { обновление по воздуху (или интерактивная миграция) прервалось: прежняя Merno уже закрыта.
    Говорим об этом и открываем её, когда запускатель и current.txt уже возвращены. }
  if (IsAutoUpdate() or (MigrateFromDir <> '')) and not InstallDone then
    ReturnOldMerno(IsAutoUpdate());
end;

function InitializeSetup(): Boolean;
var
  LegacyDir: String;
  Code: Integer;
begin
  PrevInstallDir := ReadInstalledDir();
  MigrateFromDir := RemoveBackslashUnlessRoot(Trim(ParamValue('--migrate-from')));

  { Legacy auto-update migration: HKLM\SOFTWARE\Merno\InstallDir is missing during --wait-pid update. }
  if IsAutoUpdate() and (PrevInstallDir = '') then
  begin
    if not WaitMernoClosed(True) then
    begin
      ReturnOldMerno(False);
      Result := False;
      exit;
    end;
    LegacyDir := RemoveBackslashUnlessRoot(ExpandConstant('{commonpf64}\Merno'));
    if TopMsg(FmtMessage(CustomMessage('LegacyMigrate'), [LegacyDir]), MB_YESNO) = IDYES then
    begin
      { Re-launch interactively (without /SILENT) so user can pick the installation directory. }
      Relaunched := True;
      Exec(ExpandConstant('{srcexe}'), '--migrate-from "' + LegacyDir + '"',
           ExtractFileDir(ExpandConstant('{srcexe}')), SW_SHOWNORMAL, ewNoWait, Code);
      Result := False;
      exit;
    end;
    ReturnOldMerno(False);
    Result := False;
    exit;
  end;

  Result := WaitMernoClosed(WizardSilent);
  { человек нажал «Отмена»: прежняя версия остаётся, открываем её сразу, не полагаясь на DeinitializeSetup }
  if not Result and (IsAutoUpdate() or (MigrateFromDir <> '')) then ReturnOldMerno(False);
end;

function InitializeUninstall(): Boolean;
begin
  Result := WaitMernoClosed(UninstallSilent);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RegDir, AppDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDir := ReadInstalledDir();
    AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    if (RegDir <> '') and (CompareText(RegDir, AppDir) = 0) then
    begin
      RegDeleteValue(HKLM64, MernoRegKey, MernoRegVal);
      RegDeleteKeyIfEmpty(HKLM64, MernoRegKey);
    end;
  end;
end;
