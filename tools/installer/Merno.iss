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
DisableWelcomePage=yes
DisableFinishedPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile={#Root}\Assets\app.ico
UninstallDisplayIcon={app}\Merno.exe,0
UninstallDisplayName=Merno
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
ru.InstallMerno=Установить Merno
ru.LicenseHint=Бесплатно, с открытым кодом (GPL 3.0). После установки Merno откроется сам.
ru.CheckingLatest=Проверяю последнюю версию…
ru.DownloadingLatest=Скачиваю Merno
ru.VerifyingLatest=Проверяю файл…
ru.InstallingLatest=Устанавливаю Merno
ru.VersionUnknown=Не удалось проверить версию Merno. Установка остановлена, чтобы сохранить имеющуюся копию. Проверь файл:
ru.DowngradeBlocked=Уже установлена более новая версия Merno (%1). Установка версии %2 отменена.
ru.LatestFailed=Не удалось установить Merno %1. Установка встроенной версии отменена. Повтори попытку или скачай свежий установщик.
ru.MernoRunning=Merno сейчас открыт. Закрой программу (если она свёрнута, через меню значка в трее → «Выход») и нажми «Повтор».
ru.UpdateWaiting=Обновление ждёт, пока закроется Merno. Закрой программу (в том числе через меню значка в трее → «Выход») и нажми «Повтор». При отмене останется прежняя версия.
ru.UpdateFailed=Обновление Merno не установилось. Прежняя версия сохранена, попробовать обновить можно позже.
ru.DirInvalidDrive=Выбери папку на локальном диске (не корень диска, не съёмный и не сетевой диск).
ru.DirInvalidRoot=Нельзя устанавливать в корень диска. Выбери папку (например, C:\Merno).
ru.DirInvalidSystem=Нельзя устанавливать Merno прямо в системную или общую папку (Windows, Program Files, ProgramData, Пользователи или профиль). Выбери отдельную подпапку, например D:\Programs\Merno.
ru.DirInvalidLink=Выбранная папка или путь к ней содержит символьную ссылку. Выбери обычную локальную папку.

[Tasks]
; при обновлении по воздуху ярлык на рабочем столе не появляется сам (кто ставил его раньше, у того он остаётся)
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Check: NotAutoUpdate

[InstallDelete]
; прежние запускатели после замены (занятый останется до следующего раза)
Type: files; Name: "{app}\Merno.exe.old*"

[Files]
; открытый ключ для проверки подписи version.json при онлайн-проверке (не копируется в папку программы)
Source: "{#Kit}\update-pubkey.bin"; Flags: dontcopy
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
Name: "{autodesktop}\Merno"; Filename: "{app}\Merno.exe"; Check: ShouldCreateDesktopIcon

[Run]
; после установки или обновления по воздуху Merno сразу открывается сам
Filename: "{app}\Merno.exe"; Flags: nowait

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
  LatestVersionJsonUrl = 'https://github.com/Lowomeister/Merno/releases/latest/download/version.json';
  ReleaseDownloadBaseUrl = 'https://github.com/Lowomeister/Merno/releases/download/';
  DRIVE_FIXED = 3;
  MERNO_FILE_ATTRIBUTE_REPARSE_POINT = $0400;
  INVALID_FILE_ATTRIBUTES = $FFFFFFFF;
  CRYPT_STRING_BASE64 = $00000001;
  BCRYPT_PAD_PKCS1 = $00000002;
  LMEM_FIXED_ZERO = $0040;

type
  TOnlineOutcome = (UseBundled, OnlineInstalled, OnlineFailed);

var
  Launcher, LauncherOld: String;
  LauncherMoved: Boolean;
  PrevInstallDir: String;
  { InstallDone: файлы новой версии на месте (ssPostInstall). Relaunched: прежнюю Merno уже открывали. }
  InstallDone, Relaunched: Boolean;
  DesktopIconCheck: TNewCheckBox;
  LicenseHintLabel, OnlineStatusLabel: TNewStaticText;
  OnlineBusy, CancelRequested, ExitWithoutPrompt: Boolean;
  PendingLatestVer: String;
  LastDownloadPct: Int64;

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
function LocalAlloc(uFlags: Cardinal; uBytes: THandle): THandle;
  external 'LocalAlloc@kernel32.dll stdcall';
function LocalFree(hMem: THandle): THandle;
  external 'LocalFree@kernel32.dll stdcall';
function lstrcpyW(lpString1: THandle; lpString2: String): THandle;
  external 'lstrcpyW@kernel32.dll stdcall';
function CryptStringToBinaryWSize(pszString: String; cchString, dwFlags: Cardinal;
  pbBinary: THandle; var pcbBinary: Cardinal; pdwSkip, pdwFlags: THandle): Integer;
  external 'CryptStringToBinaryW@crypt32.dll stdcall';
function CryptStringToBinaryWData(pszString: String; cchString, dwFlags: Cardinal;
  pbBinary: AnsiString; var pcbBinary: Cardinal; pdwSkip, pdwFlags: THandle): Integer;
  external 'CryptStringToBinaryW@crypt32.dll stdcall';
function BCryptOpenAlgorithmProvider(var phAlgorithm: THandle; pszAlgId: String;
  pszImplementation: THandle; dwFlags: Cardinal): Integer;
  external 'BCryptOpenAlgorithmProvider@bcrypt.dll stdcall';
function BCryptCloseAlgorithmProvider(hAlgorithm: THandle; dwFlags: Cardinal): Integer;
  external 'BCryptCloseAlgorithmProvider@bcrypt.dll stdcall';
function BCryptImportKeyPair(hAlgorithm, hImportKey: THandle; pszBlobType: String;
  var phKey: THandle; pbInput: AnsiString; cbInput, dwFlags: Cardinal): Integer;
  external 'BCryptImportKeyPair@bcrypt.dll stdcall';
function BCryptDestroyKey(hKey: THandle): Integer;
  external 'BCryptDestroyKey@bcrypt.dll stdcall';
function BCryptCreateHash(hAlgorithm: THandle; var phHash: THandle;
  pbHashObject: THandle; cbHashObject: Cardinal; pbSecret: THandle; cbSecret, dwFlags: Cardinal): Integer;
  external 'BCryptCreateHash@bcrypt.dll stdcall';
function BCryptHashData(hHash: THandle; pbInput: AnsiString; cbInput, dwFlags: Cardinal): Integer;
  external 'BCryptHashData@bcrypt.dll stdcall';
function BCryptFinishHash(hHash: THandle; pbOutput: AnsiString; cbOutput, dwFlags: Cardinal): Integer;
  external 'BCryptFinishHash@bcrypt.dll stdcall';
function BCryptDestroyHash(hHash: THandle): Integer;
  external 'BCryptDestroyHash@bcrypt.dll stdcall';
function BCryptVerifySignature(hKey: THandle; var pPaddingInfo: THandle;
  pbHash: AnsiString; cbHash: Cardinal; pbSignature: AnsiString; cbSignature, dwFlags: Cardinal): Integer;
  external 'BCryptVerifySignature@bcrypt.dll stdcall';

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

function ShouldCreateDesktopIcon(): Boolean;
begin
  if IsAutoUpdate() then
    Result := False
  else if WizardSilent() then
    Result := WizardIsTaskSelected('desktopicon')
  else if DesktopIconCheck <> nil then
    Result := DesktopIconCheck.Checked
  else
    Result := True;
end;

function ShouldCheckOnline(): Boolean;
begin
  Result := (not WizardSilent()) and (not IsAutoUpdate()) and (not HasParam('--no-online-check'));
end;

procedure SetOnlineStatus(const Msg: String);
begin
  if OnlineStatusLabel = nil then exit;
  OnlineStatusLabel.Caption := Msg;
  OnlineStatusLabel.Visible := (Msg <> '');
  OnlineStatusLabel.Update;
  WizardForm.Update;
end;

procedure SetSelectDirControlsEnabled(Enabled: Boolean);
begin
  WizardForm.DirEdit.Enabled := Enabled;
  WizardForm.DirBrowseButton.Enabled := Enabled;
  WizardForm.NextButton.Enabled := Enabled;
  if DesktopIconCheck <> nil then
    DesktopIconCheck.Enabled := Enabled;
end;

function IsValidVersionStr(const S: String): Boolean;
var
  I, Len, Dots, PartLen: Integer;
  Ch: Char;
begin
  Result := False;
  Len := Length(S);
  if (Len < 5) or (Len > 31) then exit;
  Dots := 0;
  PartLen := 0;
  for I := 1 to Len do
  begin
    Ch := S[I];
    if (Ch >= '0') and (Ch <= '9') then
    begin
      PartLen := PartLen + 1;
      if PartLen > 9 then exit;
    end
    else if Ch = '.' then
    begin
      if PartLen = 0 then exit;
      Dots := Dots + 1;
      PartLen := 0;
    end
    else
      exit;
  end;
  Result := (Dots = 2) and (PartLen > 0);
end;

function IsValidSha256Hex(const S: String): Boolean;
var
  I: Integer;
  Ch: Char;
begin
  Result := False;
  if Length(S) <> 64 then exit;
  for I := 1 to 64 do
  begin
    Ch := S[I];
    if not (((Ch >= '0') and (Ch <= '9')) or
            ((Ch >= 'a') and (Ch <= 'f')) or
            ((Ch >= 'A') and (Ch <= 'F'))) then
      exit;
  end;
  Result := True;
end;

function ReadJsonStringToken(const Raw: AnsiString; var PosIdx: Integer; var Token: String; var AsciiOnly: Boolean): Boolean;
var
  Len, B, Esc: Integer;
begin
  Result := False;
  Token := '';
  AsciiOnly := True;
  Len := Length(Raw);
  if (PosIdx > Len) or (Ord(Raw[PosIdx]) <> 34) then exit;
  PosIdx := PosIdx + 1;
  while PosIdx <= Len do
  begin
    B := Ord(Raw[PosIdx]);
    if B = 34 then
    begin
      PosIdx := PosIdx + 1;
      Result := True;
      exit;
    end
    else if B = 92 then
    begin
      PosIdx := PosIdx + 1;
      if PosIdx > Len then exit;
      Esc := Ord(Raw[PosIdx]);
      if (Esc = 34) or (Esc = 92) or (Esc = 47) then
        Token := Token + Chr(Esc)
      else
        AsciiOnly := False;
      PosIdx := PosIdx + 1;
    end
    else
    begin
      if (B >= 32) and (B <= 126) then
        Token := Token + Chr(B)
      else
        AsciiOnly := False;
      PosIdx := PosIdx + 1;
    end;
  end;
end;

function JsonExtractString(const Raw: AnsiString; const Key: String; var Value: String): Boolean;
var
  Len, I, Depth, B: Integer;
  Tok, Val: String;
  TokAscii, ValAscii: Boolean;
begin
  Result := False;
  Value := '';
  Len := Length(Raw);
  if (Len = 0) or (Len > 65536) then exit;
  I := 1;
  if (Len >= 3) and (Ord(Raw[1]) = $EF) and (Ord(Raw[2]) = $BB) and (Ord(Raw[3]) = $BF) then
    I := 4;
  Depth := 0;
  while I <= Len do
  begin
    B := Ord(Raw[I]);
    if B = 123 then
    begin
      Depth := Depth + 1;
      I := I + 1;
    end
    else if B = 125 then
    begin
      Depth := Depth - 1;
      I := I + 1;
    end
    else if B = 34 then
    begin
      if not ReadJsonStringToken(Raw, I, Tok, TokAscii) then exit;
      while (I <= Len) and ((Ord(Raw[I]) = 32) or (Ord(Raw[I]) = 9) or (Ord(Raw[I]) = 10) or (Ord(Raw[I]) = 13)) do
        I := I + 1;
      if (Depth = 1) and (I <= Len) and (Ord(Raw[I]) = 58) then
      begin
        I := I + 1;
        while (I <= Len) and ((Ord(Raw[I]) = 32) or (Ord(Raw[I]) = 9) or (Ord(Raw[I]) = 10) or (Ord(Raw[I]) = 13)) do
          I := I + 1;
        if TokAscii and (Tok = Key) then
        begin
          if (I <= Len) and (Ord(Raw[I]) = 34) and ReadJsonStringToken(Raw, I, Val, ValAscii) and ValAscii then
          begin
            Value := Val;
            Result := True;
          end;
          exit;
        end;
      end;
    end
    else
      I := I + 1;
  end;
end;

function DecodeBase64ToBytes(const Input: String; var Output: AnsiString): Boolean;
var
  Len: Cardinal;
begin
  Result := False;
  Output := '';
  if (Length(Input) = 0) or (Length(Input) > 4096) then exit;
  Len := 0;
  if CryptStringToBinaryWSize(Input, Length(Input), CRYPT_STRING_BASE64, 0, Len, 0, 0) = 0 then exit;
  if (Len = 0) or (Len > 2048) then exit;
  SetLength(Output, Len);
  if CryptStringToBinaryWData(Input, Length(Input), CRYPT_STRING_BASE64, Output, Len, 0, 0) = 0 then
  begin
    Output := '';
    exit;
  end;
  SetLength(Output, Len);
  Result := Len > 0;
end;

function VerifyFilesSignature(const Ver, ShaHex, SigBase64: String): Boolean;
var
  PubKeyPath: String;
  PubKeyBlob, SigBytes, PayloadAnsi, HashBytes: AnsiString;
  hShaAlg, hHash, hRsaAlg, hKey, AlgPtr, PaddingInfo: THandle;
  Status: Integer;
begin
  Result := False;
  hShaAlg := 0;
  hHash := 0;
  hRsaAlg := 0;
  hKey := 0;
  AlgPtr := 0;
  try
    ExtractTemporaryFile('update-pubkey.bin');
    PubKeyPath := ExpandConstant('{tmp}\update-pubkey.bin');
    if (not LoadStringFromFile(PubKeyPath, PubKeyBlob)) or (Length(PubKeyBlob) < 24) then
    begin
      Log('Online check: failed to load embedded public key blob');
      exit;
    end;
    if not DecodeBase64ToBytes(SigBase64, SigBytes) then
    begin
      Log('Online check: invalid base64 in sig_files');
      exit;
    end;

    PayloadAnsi := AnsiString('files-v1|' + Ver + '|' + ShaHex);
    try
      Status := BCryptOpenAlgorithmProvider(hShaAlg, 'SHA256', 0, 0);
      if Status <> 0 then begin Log('BCryptOpenAlgorithmProvider(SHA256) failed: ' + IntToStr(Status)); exit; end;
      Status := BCryptCreateHash(hShaAlg, hHash, 0, 0, 0, 0, 0);
      if Status <> 0 then begin Log('BCryptCreateHash failed: ' + IntToStr(Status)); exit; end;
      Status := BCryptHashData(hHash, PayloadAnsi, Length(PayloadAnsi), 0);
      if Status <> 0 then begin Log('BCryptHashData failed: ' + IntToStr(Status)); exit; end;
      HashBytes := '';
      SetLength(HashBytes, 32);
      Status := BCryptFinishHash(hHash, HashBytes, 32, 0);
      if Status <> 0 then begin Log('BCryptFinishHash failed: ' + IntToStr(Status)); exit; end;

      Status := BCryptOpenAlgorithmProvider(hRsaAlg, 'RSA', 0, 0);
      if Status <> 0 then begin Log('BCryptOpenAlgorithmProvider(RSA) failed: ' + IntToStr(Status)); exit; end;
      Status := BCryptImportKeyPair(hRsaAlg, 0, 'RSAPUBLICBLOB', hKey, PubKeyBlob, Length(PubKeyBlob), 0);
      if Status <> 0 then begin Log('BCryptImportKeyPair failed: ' + IntToStr(Status)); exit; end;

      { BCRYPT_PKCS1_PADDING_INFO is a single LPCWSTR field; passing PaddingInfo (THandle holding AlgPtr)
        by var matches its exact memory layout on both 32-bit and 64-bit Inno Setup builds. }
      AlgPtr := LocalAlloc(LMEM_FIXED_ZERO, 16);
      if AlgPtr = 0 then exit;
      lstrcpyW(AlgPtr, 'SHA256');
      PaddingInfo := AlgPtr;

      Status := BCryptVerifySignature(hKey, PaddingInfo, HashBytes, 32, SigBytes, Length(SigBytes), BCRYPT_PAD_PKCS1);
      if Status = 0 then
        Result := True
      else
        Log('Online check: RSA signature rejected, status=' + IntToStr(Status));
    finally
      if AlgPtr <> 0 then LocalFree(AlgPtr);
      if hKey <> 0 then BCryptDestroyKey(hKey);
      if hRsaAlg <> 0 then BCryptCloseAlgorithmProvider(hRsaAlg, 0);
      if hHash <> 0 then BCryptDestroyHash(hHash);
      if hShaAlg <> 0 then BCryptCloseAlgorithmProvider(hShaAlg, 0);
    end;
  except
    Log('Online check: signature verification exception: ' + GetExceptionMessage);
    Result := False;
  end;
end;

function OnVersionJsonDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := not CancelRequested;
end;

function OnLatestDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
var
  Pct: Int64;
begin
  if ProgressMax > 0 then
  begin
    Pct := (Progress * 100) div ProgressMax;
    if Pct <> LastDownloadPct then
    begin
      LastDownloadPct := Pct;
      SetOnlineStatus(CustomMessage('DownloadingLatest') + ' ' + PendingLatestVer + '… ' + IntToStr(Pct) + '%');
    end;
  end;
  Result := not CancelRequested;
end;

{ При переносе прежняя папка удаляется. Проверяем тот же путь, что и при очистке. }
function PreviousInstallDir(): String;
begin
  Result := PrevInstallDir;
  if Result = '' then Result := ExpandConstant('{commonpf64}\Merno');
end;

function CheckDirectoryVersion(const Dir, Candidate: String): String;
var
  Marker, Installed: String;
  Raw: AnsiString;
  InstalledPacked, CandidatePacked, Size: Int64;
begin
  Result := '';
  Marker := RemoveBackslashUnlessRoot(Dir) + '\current.txt';
  if not FileExists(Marker) then exit;
  Result := CustomMessage('VersionUnknown') + #13#10 + Marker;
  if not FileSize64(Marker, Size) or (Size > 64) then exit;
  if not LoadStringFromFile(Marker, Raw) then exit;
  Installed := Trim(String(Raw));
  if not IsValidVersionStr(Installed) or not StrToVersion(Installed, InstalledPacked) or
     not StrToVersion(Candidate, CandidatePacked) then exit;
  if ComparePackedVersion(InstalledPacked, CandidatePacked) > 0 then
    Result := FmtMessage(CustomMessage('DowngradeBlocked'), [Installed, Candidate])
  else
    Result := '';
end;

function CheckInstallVersion(const TargetDir, Candidate: String): String;
var
  OldDir: String;
begin
  Result := CheckDirectoryVersion(TargetDir, Candidate);
  OldDir := PreviousInstallDir();
  if (Result = '') and (CompareText(OldDir, TargetDir) <> 0) then
    Result := CheckDirectoryVersion(OldDir, Candidate);
  if Result <> '' then Log(Result);
end;

{ Сбой проверки до запуска допускает автономную установку. После попытки запуска
  дочерний установщик мог изменить файлы, повторную установку не начинаем. }
function TryInstallLatestOnline(const TargetDir: String; var Failure: String): TOnlineOutcome;
var
  JsonPath, LatestExe, LatestVer, LatestSha, LatestSig, DownloadUrl, TasksArg, Args: String;
  JsonRaw: AnsiString;
  LatestPacked, BundledPacked: Int64;
  ResultCode: Integer;
begin
  Result := UseBundled;
  CancelRequested := False;
  OnlineBusy := True;
  PendingLatestVer := '';
  LastDownloadPct := -1;
  JsonPath := ExpandConstant('{tmp}\latest-version.json');
  LatestExe := ExpandConstant('{tmp}\Merno-Latest-Setup.exe');

  SetSelectDirControlsEnabled(False);
  try
    try
      SetOnlineStatus(CustomMessage('CheckingLatest'));
      DeleteFile(JsonPath);
      DownloadTemporaryFile(LatestVersionJsonUrl, 'latest-version.json', '', @OnVersionJsonDownloadProgress);
      if CancelRequested then exit;

      if not LoadStringFromFile(JsonPath, JsonRaw) then
      begin
        Log('Online check: unable to read latest-version.json');
        exit;
      end;

      if (not JsonExtractString(JsonRaw, 'version', LatestVer)) or
         (not JsonExtractString(JsonRaw, 'setup_sha256', LatestSha)) or
         (not JsonExtractString(JsonRaw, 'sig_files', LatestSig)) then
      begin
        Log('Online check: missing version, setup_sha256, or sig_files in version.json');
        exit;
      end;

      if (not IsValidVersionStr(LatestVer)) or (not IsValidSha256Hex(LatestSha)) then
      begin
        Log('Online check: invalid version or setup_sha256 format');
        exit;
      end;

      if (not StrToVersion(LatestVer, LatestPacked)) or
         (not StrToVersion('{#MernoVer}', BundledPacked)) then
      begin
        Log('Online check: failed to parse version numbers');
        exit;
      end;

      if ComparePackedVersion(LatestPacked, BundledPacked) <= 0 then
      begin
        Log('Online check: bundled version {#MernoVer} is current (latest ' + LatestVer + ')');
        exit;
      end;

      SetOnlineStatus(CustomMessage('VerifyingLatest'));
      if not VerifyFilesSignature(LatestVer, LatestSha, LatestSig) then
      begin
        Log('Online check: sig_files verification failed; falling back to bundled installer');
        exit;
      end;

      PendingLatestVer := LatestVer;
      DownloadUrl := ReleaseDownloadBaseUrl + LatestVer + '/Merno-Setup.exe';
      SetOnlineStatus(CustomMessage('DownloadingLatest') + ' ' + LatestVer + '…');
      DeleteFile(LatestExe);
      DownloadTemporaryFile(DownloadUrl, 'Merno-Latest-Setup.exe', Lowercase(LatestSha), @OnLatestDownloadProgress);
      if CancelRequested then exit;

      SetOnlineStatus(CustomMessage('VerifyingLatest'));
      if CompareText(GetSHA256OfFile(LatestExe), LatestSha) <> 0 then
      begin
        Log('Online check: downloaded Merno-Setup.exe hash mismatch; falling back to bundled installer');
        DeleteFile(LatestExe);
        exit;
      end;

      if (DesktopIconCheck <> nil) and DesktopIconCheck.Checked then
        TasksArg := '/TASKS="desktopicon"'
      else
        TasksArg := '/TASKS="!desktopicon"';
      Args := '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR="' + TargetDir + '" ' + TasksArg + ' --no-online-check';

      Result := OnlineFailed;
      Failure := CheckInstallVersion(TargetDir, LatestVer);
      if Failure <> '' then exit;
      Failure := FmtMessage(CustomMessage('LatestFailed'), [LatestVer]);
      SetOnlineStatus(CustomMessage('InstallingLatest') + ' ' + LatestVer + '…');
      WizardForm.CancelButton.Enabled := False;
      Log('Online check: launching verified installer ' + LatestVer + ' with ' + Args);
      if Exec(LatestExe, Args, ExtractFileDir(LatestExe), SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode) and
         (ResultCode = 0) then
      begin
        Log('Online check: latest installer ' + LatestVer + ' succeeded');
        Result := OnlineInstalled;
      end
      else
      begin
        Failure := Failure + #13#10 + 'Код ошибки: ' + IntToStr(ResultCode);
        Log('Online check: latest installer failed, exit=' + IntToStr(ResultCode));
      end;
    except
      Log('Online check skipped/failed: ' + GetExceptionMessage);
      if Result = OnlineFailed then Failure := Failure + #13#10 + GetExceptionMessage;
    end;
  finally
    OnlineBusy := False;
    DeleteFile(LatestExe);
    DeleteFile(JsonPath);
    WizardForm.CancelButton.Enabled := True;
    if Result <> OnlineInstalled then
    begin
      SetOnlineStatus('');
      SetSelectDirControlsEnabled(True);
    end;
  end;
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
  if (Length(Dir) = 3) and (Dir[2] = ':') and (Dir[3] = '\') then
  begin
    ErrorMsg := CustomMessage('DirInvalidRoot');
    exit;
  end;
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

{ Общая точка перед записью файлов, в том числе для /SILENT и автономного режима. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := CheckInstallVersion(ExpandConstant('{app}'), '{#MernoVer}');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Err, TargetDir: String;
  Outcome: TOnlineOutcome;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if not ValidateInstallDir(WizardDirValue, Err) then
    begin
      TopMsg(Err, MB_OK);
      Result := False;
      exit;
    end;
    if ShouldCheckOnline() then
    begin
      TargetDir := RemoveBackslashUnlessRoot(Trim(WizardDirValue));
      Outcome := TryInstallLatestOnline(TargetDir, Err);
      if Outcome = OnlineInstalled then
      begin
        ExitWithoutPrompt := True;
        WizardForm.CancelButton.Enabled := True;
        WizardForm.Close;
        Result := False;
        exit;
      end;
      if Outcome = OnlineFailed then
      begin
        TopMsg(Err, MB_OK);
        Result := False;
        exit;
      end;
      if CancelRequested then
      begin
        CancelRequested := False;
        Result := False;
        exit;
      end;
    end;
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectTasks);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectDir then
    WizardForm.NextButton.Caption := CustomMessage('InstallMerno');
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if ExitWithoutPrompt then
  begin
    Cancel := True;
    Confirm := False;
  end
  else if OnlineBusy then
  begin
    CancelRequested := True;
    Cancel := False;
    Confirm := False;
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
  останется без программы. Берём InstallDir из реестра (или Program Files\Merno). }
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
  OldDir, NewDir, Schtasks: String;
  Code: Integer;
begin
  NewDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  OldDir := PreviousInstallDir();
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
var
  NewBtnWidth: Integer;
begin
  if IsAutoUpdate() and (PrevInstallDir <> '') then
    WizardForm.DirEdit.Text := PrevInstallDir;

  NewBtnWidth := ScaleX(148);
  if WizardForm.NextButton.Width < NewBtnWidth then
  begin
    WizardForm.NextButton.Left := WizardForm.NextButton.Left - (NewBtnWidth - WizardForm.NextButton.Width);
    WizardForm.NextButton.Width := NewBtnWidth;
  end;

  DesktopIconCheck := TNewCheckBox.Create(WizardForm);
  DesktopIconCheck.Parent := WizardForm.SelectDirPage;
  DesktopIconCheck.Left := WizardForm.DirEdit.Left;
  DesktopIconCheck.Top := WizardForm.DirEdit.Top + WizardForm.DirEdit.Height + ScaleY(12);
  DesktopIconCheck.Width := WizardForm.SelectDirPage.Width - DesktopIconCheck.Left;
  DesktopIconCheck.Height := ScaleY(20);
  DesktopIconCheck.Caption := CustomMessage('DesktopIcon');
  DesktopIconCheck.Checked := NotAutoUpdate();

  LicenseHintLabel := TNewStaticText.Create(WizardForm);
  LicenseHintLabel.Parent := WizardForm.SelectDirPage;
  LicenseHintLabel.Left := WizardForm.DirEdit.Left;
  LicenseHintLabel.Top := DesktopIconCheck.Top + DesktopIconCheck.Height + ScaleY(6);
  LicenseHintLabel.Width := WizardForm.SelectDirPage.Width - LicenseHintLabel.Left;
  LicenseHintLabel.Height := ScaleY(30);
  LicenseHintLabel.AutoSize := False;
  LicenseHintLabel.WordWrap := True;
  LicenseHintLabel.Caption := CustomMessage('LicenseHint');

  OnlineStatusLabel := TNewStaticText.Create(WizardForm);
  OnlineStatusLabel.Parent := WizardForm.SelectDirPage;
  OnlineStatusLabel.Left := WizardForm.DirEdit.Left;
  OnlineStatusLabel.Top := LicenseHintLabel.Top + LicenseHintLabel.Height + ScaleY(6);
  OnlineStatusLabel.Width := WizardForm.SelectDirPage.Width - OnlineStatusLabel.Left;
  OnlineStatusLabel.Height := ScaleY(20);
  OnlineStatusLabel.AutoSize := False;
  OnlineStatusLabel.WordWrap := True;
  OnlineStatusLabel.Caption := '';
  OnlineStatusLabel.Visible := False;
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
  { обновление по воздуху прервалось: прежняя Merno уже закрыта.
    Говорим об этом и открываем её, когда запускатель и current.txt уже возвращены. }
  if IsAutoUpdate() and not InstallDone then
    ReturnOldMerno(True);
end;

function InitializeSetup(): Boolean;
begin
  PrevInstallDir := ReadInstalledDir();
  if IsAutoUpdate() and (PrevInstallDir = '') then
    PrevInstallDir := RemoveBackslashUnlessRoot(ExpandConstant('{commonpf64}\Merno'));

  Result := WaitMernoClosed(WizardSilent);
  { человек нажал «Отмена»: прежняя версия остаётся, открываем её сразу, не полагаясь на DeinitializeSetup }
  if not Result and IsAutoUpdate() then ReturnOldMerno(False);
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
