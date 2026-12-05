; DeckOS kurulumu. Derlemek için: installer\build.ps1
;
; Tek kurulumda:
;   - Sunucu (tek dosya, .NET içinde) + web istemcisi → Program Files\DeckOS
;   - Varsayılan düzen/ayarlar → %ProgramData%\DeckOS\config (kullanıcı yazabilir)
;   - PawnIO sürücüsü (CPU sıcaklığı, saat, güç için) — kurulu değilse resmi GitHub sürümünden
;     indirilir, SHA-256 doğrulanır, sessiz kurulur. Lisansı yeniden dağıtımı açıkça izin
;     vermediği için pakete gömülmez.
;   - OpenRGB (RGB kontrolü, GPL-2.0, değiştirilmeden) → {app}\openrgb; sunucu onu arka planda,
;     yalnız 127.0.0.1'e açık olarak başlatır. Lisans ve kaynak bilgisi aynı klasörde.
;   - Güvenlik duvarı izni (yalnız Özel/Etki alanı ağları)
;   - Oturum açılınca yönetici olarak, UAC sorusu olmadan otomatik başlatma (zamanlanmış görev)

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#define AppName "DeckOS"
#define ExeName "DeckOS.exe"
#define TaskName "DeckOS"
#define PawnIOUrl "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
#define PawnIOSha256 "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"

[Setup]
AppId={{6C1F0E5B-6A0B-4C49-9C8E-2F1B7B3D9A51}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=DeckOS
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=DeckOS-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#ExeName}
UninstallDisplayName={#AppName}
CloseApplications=no
MinVersion=10.0

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "register-task.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion
; Varsayılanlar her güncellemede yenilenir; kullanıcının layout.json / settings.json dosyalarına dokunulmaz
; (sunucu ilk açılışta varsayılandan kopyalar).
Source: "..\config\layout.default.json"; DestDir: "{commonappdata}\{#AppName}\config"; Flags: ignoreversion
Source: "..\config\settings.default.json"; DestDir: "{commonappdata}\{#AppName}\config"; Flags: ignoreversion

[InstallDelete]
; 0.1.0'ın exe adı (artık DeckOS.exe).
Type: files; Name: "{app}\DeckOS.Server.exe"

[Dirs]
; Ayarları Not Defteri ile yönetici olmadan düzenleyebilmek için.
Name: "{commonappdata}\{#AppName}"; Permissions: users-modify

[INI]
Filename: "{app}\Panel.url"; Section: "InternetShortcut"; Key: "URL"; String: "http://localhost:8770/"

[Icons]
; Başlat menüsü: sunucuyu görevle başlat (yönetici, UAC sorusu yok) ve paneli aç.
Name: "{autoprograms}\{#AppName}\DeckOS'ı başlat"; Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""{#TaskName}"""; IconFilename: "{app}\{#ExeName}"; Flags: runminimized
Name: "{autoprograms}\{#AppName}\Paneli aç"; Filename: "{app}\Panel.url"
Name: "{autoprograms}\{#AppName}\Ayarlar klasörü"; Filename: "{commonappdata}\{#AppName}\config"

[Run]
; 1) PawnIO (indirildiyse)
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "PawnIO sürücüsü kuruluyor..."; Flags: waituntilterminated; Check: ShouldInstallPawnIO
; 2) Güvenlik duvarı (yalnız yerel ağ, her ağ türü; DeckOS açılışta da denetler): önce eski kuralı sil (güncellemede çift kayıt olmasın), sonra ekle.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow program=""{app}\{#ExeName}"" enable=yes profile=any remoteip=localsubnet"; StatusMsg: "Güvenlik duvarı izni ekleniyor..."; Flags: runhidden waituntilterminated
; 3) Otomatik başlatma görevi
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-task.ps1"" -ExePath ""{app}\{#ExeName}"""; StatusMsg: "Otomatik başlatma ayarlanıyor..."; Flags: runhidden waituntilterminated
; 4) Şimdi başlat
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""{#TaskName}"""; StatusMsg: "DeckOS başlatılıyor..."; Flags: runhidden waituntilterminated
; Bitiş sayfası
Filename: "{app}\Panel.url"; Description: "Paneli tarayıcıda aç"; Flags: postinstall shellexec nowait skipifsilent

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/End /TN ""{#TaskName}"""; Flags: runhidden waituntilterminated; RunOnceId: "EndTask"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#ExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "KillServer"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM OpenRGB.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillOpenRgb"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#TaskName}"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteTask"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden waituntilterminated; RunOnceId: "DeleteFirewall"
; PawnIO kaldırılmaz: başka programlar (LibreHardwareMonitor, FanControl...) da kullanıyor olabilir.
; %ProgramData%\DeckOS (düzen, ayarlar, loglar) korunur.

[Code]
var
  DownloadPage: TDownloadWizardPage;

function PawnIOInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

function ShouldInstallPawnIO: Boolean;
begin
  Result := (not PawnIOInstalled) and FileExists(ExpandConstant('{tmp}\PawnIO_setup.exe'));
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing),
    'PawnIO sürücüsü indiriliyor (CPU sıcaklığı ve saat için gerekli)...', nil);
end;

// "Kur"a basılınca: PawnIO yoksa resmi sürümü indir ve SHA-256 doğrula.
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID <> wpReady) or PawnIOInstalled then
    Exit;

  DownloadPage.Clear;
  DownloadPage.Add('{#PawnIOUrl}', 'PawnIO_setup.exe', '{#PawnIOSha256}');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if SuppressibleMsgBox('PawnIO indirilemedi: ' + GetExceptionMessage + #13#10#13#10 +
          'Kuruluma PawnIO olmadan devam edilsin mi? CPU sıcaklığı, saat ve güç görünmez; ' +
          'daha sonra https://pawnio.eu adresinden kurabilirsiniz.',
          mbConfirmation, MB_YESNO, IDYES) = IDNO then
        Result := False;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

// Güncellemede çalışan sunucuyu durdur: exe kilitliyken üzerine yazılamaz.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/End /TN "{#TaskName}"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#ExeName}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM DeckOS.Server.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  // Sunucunun başlattığı OpenRGB de dosyalarını kilitler.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM OpenRGB.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
