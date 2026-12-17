Unicode true
RequestExecutionLevel user
SetCompressor zlib
CRCCheck force
ManifestDPIAware true
!include MUI2.nsh
!include x64.nsh
!include WinVer.nsh
!include nsDialogs.nsh
!include FileFunc.nsh

!define PRODUCT "Vector Mod"
!define LEGACY "Vector Multiplayer"
!ifdef TEST_ID
    !define NAME "${PRODUCT} ${TEST_ID}"
    !define ID "${LEGACY} ${TEST_ID}"
!else
    !define NAME "${PRODUCT}"
    !define ID "${LEGACY}"
!endif
!define TARGET "$LOCALAPPDATA\Programs\${NAME}"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\${ID}"
!define EXE "${PRODUCT}.exe"
Name "${NAME}"
OutFile "${OUTPUT}\VectorModSetup.exe"
InstallDir "${TARGET}"
InstallDirRegKey HKCU "${ARP}" "InstallLocation"
BrandingText "${PRODUCT} ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${PRODUCT}"
VIAddVersionKey "FileDescription" "${PRODUCT} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 blackfigure0"
ShowInstDetails show
ShowUninstDetails show
Var launcher
Var shortcutName
Var game
Var field
Var slot
Var session
Var profileHandle
Var desktopShortcut
Var startShortcut
Var desktopField
Var startField

!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Welcome to Vector Mod Setup"
!define MUI_WELCOMEPAGE_TEXT "Setup will guide you through installing Vector Mod.$\r$\n$\r$\nYou will choose your original Vector game, a separate folder for the mod, and the shortcuts you want to create.$\r$\n$\r$\nClose Vector Mod before continuing. Your game files, saves and mod settings will be kept.$\r$\n$\r$\nClick Next to continue."
!insertmacro MUI_PAGE_WELCOME
Page custom GamePage ReadGame
!define MUI_DIRECTORYPAGE_TEXT_TOP "Choose where to install Vector Mod. This folder contains the mod, its settings and logs. Your original Steam game stays in its own folder."
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ReadDestination
!insertmacro MUI_PAGE_DIRECTORY
Page custom ShortcutPage ReadShortcuts
Page custom ReviewPage
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\$launcher"
!define MUI_FINISHPAGE_RUN_TEXT "Launch Vector Mod"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "Remove Vector Mod and its selected shortcuts? Your game, saves, mod settings and logs will be kept."
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro Fail reason
    ReadEnvStr $9 VECTOR_SETUP_ERROR_LOG
    ${If} $9 != ""
        FileOpen $8 "$9" w
        FileWriteUTF16LE /BOM $8 "${reason}$\r$\nDestination: $INSTDIR$\r$\nGame: $game$\r$\nResult: $0"
        FileClose $8
    ${EndIf}
    MessageBox MB_ICONSTOP|MB_OK "${reason}" /SD IDOK
    SetErrorLevel 1
    Abort
!macroend

!macro Prerequisites
    SetShellVarContext current
    StrCpy $launcher "${EXE}"
    StrCpy $shortcutName "${NAME}"
    ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
    ReadRegStr $1 HKCU "${ARP}" "DisplayIcon"
    ${If} $0 != ""
    ${AndIf} $1 == "$0\${LEGACY}.exe"
        StrCpy $launcher "${LEGACY}.exe"
        StrCpy $shortcutName "${ID}"
    ${EndIf}
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastWin10}
        !insertmacro Fail "Vector Mod requires 64-bit Windows 10 or later."
    ${EndIf}
    ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
    ${If} $0 < 528040
        !insertmacro Fail "Install Microsoft .NET Framework 4.8 or later through Windows Update and retry."
    ${EndIf}
    InitPluginsDir
    SetOutPath "$PLUGINSDIR"
    File "${OUTPUT}\${EXE}"
!macroend

Function .onInit
    !insertmacro Prerequisites
    StrCpy $desktopShortcut 1
    StrCpy $startShortcut 1
    ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
    ${If} $0 != ""
        StrCpy $desktopShortcut 0
        ClearErrors
        ReadRegDWORD $desktopShortcut HKCU "${ARP}" "DesktopShortcut"
        ${If} ${Errors}
            StrCpy $desktopShortcut 0
        ${EndIf}
        ClearErrors
        ReadRegDWORD $startShortcut HKCU "${ARP}" "StartMenuShortcut"
        ${If} ${Errors}
            StrCpy $startShortcut 1
        ${EndIf}
    ${EndIf}
    ${GetParameters} $1
    ClearErrors
    ${GetOptions} $1 "/DESKTOP=" $0
    ${IfNot} ${Errors}
        StrCpy $desktopShortcut $0
    ${EndIf}
    ClearErrors
    ${GetOptions} $1 "/STARTMENU=" $0
    ${IfNot} ${Errors}
        StrCpy $startShortcut $0
    ${EndIf}
    ${If} $desktopShortcut != 0
    ${AndIf} $desktopShortcut != 1
        !insertmacro Fail "Use /DESKTOP=0 or /DESKTOP=1."
    ${EndIf}
    ${If} $startShortcut != 0
    ${AndIf} $startShortcut != 1
        !insertmacro Fail "Use /STARTMENU=0 or /STARTMENU=1."
    ${EndIf}
    SetOutPath "$PLUGINSDIR\bin"
    File "${PAYLOAD}\bin\vmod.exe"
    ReadEnvStr $game VECTOR_SETUP_GAME
    ${If} $game == ""
        ExecWait '"$PLUGINSDIR\${EXE}" --detect "$INSTDIR\data"' $0
        ${If} $0 == 0
            FileOpen $1 "$PLUGINSDIR\detected.txt" r
            FileReadUTF16LE $1 $game
            FileClose $1
        ${EndIf}
    ${EndIf}
FunctionEnd

Function GamePage
    !insertmacro MUI_HEADER_TEXT "Locate Vector" "Choose the folder containing the original Steam game."
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        !insertmacro Fail "Could not open the game selection page."
    ${EndIf}
    ${NSD_CreateLabel} 0 0 100% 12u "Vector installation"
    Pop $0
    ${NSD_CreateDirRequest} 0 15u 76% 14u "$game"
    Pop $field
    ${NSD_CreateBrowseButton} 78% 14u 22% 16u "Browse..."
    Pop $0
    ${NSD_OnClick} $0 Browse
    ${NSD_CreateLabel} 0 39u 100% 30u "If no supported copy was found, open Steam, right-click Vector and choose Manage > Browse local files. Select that folder here."
    Pop $0
    ${NSD_CreateLabel} 0 78u 100% 32u "This is your original game folder. Setup reads it to verify Vector and prepare the mod."
    Pop $0
    ${NSD_CreateLabel} 0 119u 100% 22u "On the next page, choose where to install Vector Mod separately."
    Pop $0
    nsDialogs::Show
FunctionEnd

Function Browse
    Pop $0
    ${NSD_GetText} $field $game
    nsDialogs::SelectFolderDialog "Select your Vector folder" "$game"
    Pop $0
    ${If} $0 != error
        ${NSD_SetText} $field $0
    ${EndIf}
FunctionEnd

Function ReadGame
    ${NSD_GetText} $field $game
    Call ValidateGame
FunctionEnd

Function ValidateGame
    ${If} $game == ""
        !insertmacro Fail "Select a folder containing Vector.exe and Vector.s86."
    ${EndIf}
    GetFullPathName $game "$game"
    ClearErrors
    ExecWait '"$PLUGINSDIR\${EXE}" --validate "$game\Vector.exe"' $0
    ${If} ${Errors}
    ${OrIf} $0 != 0
        !insertmacro Fail "Unsupported or incomplete Vector. Verify the files in Steam, then select the folder containing Vector.exe and Vector.s86."
    ${EndIf}
FunctionEnd

Function ReadDestination
    ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
    ${If} $0 != ""
    ${AndIf} $0 != "$INSTDIR"
        !insertmacro Fail "Vector Mod is already installed in $0.$\r$\n$\r$\nUse that folder to repair or upgrade. To move it, back up its data folder and uninstall it first."
    ${EndIf}
    ClearErrors
    ExecWait '"$PLUGINSDIR\${EXE}" --destination "$INSTDIR" "$game"' $0
    ${If} ${Errors}
    ${OrIf} $0 != 0
        !insertmacro Fail "Choose an empty local folder outside your Vector game folder, or an existing Vector Mod installation. Avoid drive roots and directory links."
    ${EndIf}
FunctionEnd

Function ShortcutPage
    !insertmacro MUI_HEADER_TEXT "Choose shortcuts" "Choose how you want to open Vector Mod."
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        !insertmacro Fail "Could not open the shortcut selection page."
    ${EndIf}
    ${NSD_CreateLabel} 0 0 100% 26u "Create shortcuts for your Windows account. You can change these choices when you run Setup again."
    Pop $0
    ${NSD_CreateCheckbox} 0 40u 100% 16u "Create a Desktop shortcut"
    Pop $desktopField
    ${NSD_SetState} $desktopField $desktopShortcut
    ${NSD_OnClick} $desktopField ShortcutChanged
    ${NSD_CreateCheckbox} 0 66u 100% 16u "Create a Start menu shortcut"
    Pop $startField
    ${NSD_SetState} $startField $startShortcut
    ${NSD_OnClick} $startField ShortcutChanged
    ${NSD_CreateLabel} 0 105u 100% 36u "You can also open $launcher directly from the installation folder."
    Pop $0
    nsDialogs::Show
FunctionEnd

Function ReadShortcuts
    ${NSD_GetState} $desktopField $desktopShortcut
    ${NSD_GetState} $startField $startShortcut
FunctionEnd

Function ShortcutChanged
    Pop $0
    Call ReadShortcuts
FunctionEnd

Function ReviewPage
    !insertmacro MUI_HEADER_TEXT "Ready to install" "Review your choices, then click Install."
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        !insertmacro Fail "Could not open the installation summary."
    ${EndIf}
    ${NSD_CreateLabel} 0 0 100% 12u "Original Vector game (kept in place):"
    Pop $0
    ${NSD_CreateText} 0 14u 100% 14u "$game"
    Pop $0
    SendMessage $0 ${EM_SETREADONLY} 1 0
    ${NSD_CreateLabel} 0 39u 100% 12u "Vector Mod destination:"
    Pop $0
    ${NSD_CreateText} 0 53u 100% 14u "$INSTDIR"
    Pop $0
    SendMessage $0 ${EM_SETREADONLY} 1 0
    StrCpy $1 "No"
    StrCpy $2 "No"
    ${If} $desktopShortcut == 1
        StrCpy $1 "Yes"
    ${EndIf}
    ${If} $startShortcut == 1
        StrCpy $2 "Yes"
    ${EndIf}
    ${NSD_CreateLabel} 0 80u 100% 28u "Desktop shortcut: $1$\r$\nStart menu shortcut: $2"
    Pop $0
    ${NSD_CreateLabel} 0 118u 100% 24u "Settings and logs are kept in the destination's data folder, including after uninstall."
    Pop $0
    nsDialogs::Show
FunctionEnd

!macro Lock
    ClearErrors
    ExecWait '"$PLUGINSDIR\${EXE}" --inspect "$INSTDIR"' $0
    ${If} ${Errors}
    ${OrIf} $0 != 0
        !insertmacro Fail "Cannot safely access this installation. Check permissions and remove directory links in $INSTDIR."
    ${EndIf}
    StrCpy $1 ""
    FileOpen $0 "$INSTDIR\data\owner.txt" r
    FileRead $0 $1
    FileClose $0
    ${If} $1 != "Vector Multiplayer 1"
        !insertmacro Fail "This folder belongs to a different installation. Move it first: $INSTDIR"
    ${EndIf}
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\data\session.lock", i 0xc0000000, i 0, p 0, i 4, i 128, p 0) p .r0'
    StrCpy $session $0
    ${If} $session == -1
        !insertmacro Fail "Close Vector Mod and other Setup windows, then retry."
    ${EndIf}
    ${If} ${FileExists} "$INSTDIR\data\profiles\profile-multiplayer\session.lock"
        System::Call 'kernel32::CreateFileW(w "$INSTDIR\data\profiles\profile-multiplayer\session.lock", i 0x80000000, i 0, p 0, i 3, i 128, p 0) p .r0'
        StrCpy $profileHandle $0
        ${If} $profileHandle == -1
            !insertmacro Fail "Close the running game and retry."
        ${EndIf}
    ${EndIf}
!macroend

!macro Unlock
    ${If} $profileHandle != ""
        System::Call 'kernel32::CloseHandle(p $profileHandle)'
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p $session)'
!macroend

!macro RemoveFile path
    Delete "${path}"
    ${If} ${FileExists} "${path}"
        !insertmacro Fail "Could not remove ${path}. Close running copies and check permissions."
    ${EndIf}
!macroend

!macro CleanSlot
    ${If} ${FileExists} "$INSTDIR\$slot\payload.sha256"
        ClearErrors
        ExecWait '"$PLUGINSDIR\${EXE}" --clean-payload "$INSTDIR\$slot"' $0
        ${If} ${Errors}
        ${OrIf} $0 != 0
            !insertmacro Fail "Cannot clean the previous payload in $INSTDIR\$slot. Check its checksum manifest, close running copies and retry."
        ${EndIf}
    ${EndIf}
    !include "${OUTPUT}\remove.nsh"
!macroend

!macro Replace source target
    System::Call 'kernel32::MoveFileExW(w "${source}", w "${target}", i 9) i .r0'
    ${If} $0 == 0
        !insertmacro Fail "Cannot replace ${target}. Close running copies and check free space and permissions."
    ${EndIf}
!macroend

!macro CheckShortcut folder requested key legacy
    ClearErrors
    ReadRegDWORD $0 HKCU "${ARP}" "${key}"
    ${If} ${Errors}
        ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
        ${If} $0 != ""
            StrCpy $0 ${legacy}
        ${Else}
            StrCpy $0 0
        ${EndIf}
    ${EndIf}
    ${If} ${requested} == 1
    ${AndIf} $0 != 1
    ${AndIf} ${FileExists} "${folder}\$shortcutName.lnk"
        !insertmacro Fail "Move the existing shortcut before continuing: ${folder}\$shortcutName.lnk"
    ${EndIf}
!macroend

Section "Vector Mod"
    Call ValidateGame
    Call ReadDestination
    !insertmacro CheckShortcut "$SMPROGRAMS" $startShortcut StartMenuShortcut 1
    !insertmacro CheckShortcut "$DESKTOP" $desktopShortcut DesktopShortcut 0
    ${IfNot} ${FileExists} "$INSTDIR\data\owner.txt"
        CreateDirectory "$INSTDIR\data"
        FileOpen $0 "$INSTDIR\data\owner.txt" w
        FileWrite $0 "Vector Multiplayer 1"
        FileClose $0
    ${EndIf}
    !insertmacro Lock
    StrCpy $slot A
    ${If} ${FileExists} "$INSTDIR\active.txt"
        FileOpen $0 "$INSTDIR\active.txt" r
        FileRead $0 $1
        FileClose $0
        ${If} $1 == A
            StrCpy $slot B
        ${ElseIf} $1 != B
            !insertmacro Fail "Invalid active version. Uninstall and reinstall to keep your settings."
        ${EndIf}
    ${EndIf}
    !insertmacro CleanSlot
    ${If} ${FileExists} "$INSTDIR\$slot\*.*"
        !insertmacro Fail "Move remaining files out of $INSTDIR\$slot before retrying."
    ${EndIf}
    SetOutPath "$INSTDIR\$slot"
    File /r "${PAYLOAD}\*"
    ClearErrors
    ExecWait '"$PLUGINSDIR\${EXE}" --prepare "$INSTDIR\$slot" "$game\Vector.exe"' $0
    ${If} ${Errors}
    ${OrIf} $0 != 0
        !insertmacro Fail "Cannot verify the client or generate its Store preview. Verify Vector in Steam and check free space."
    ${EndIf}
    SetOutPath "$INSTDIR"
    ClearErrors
    File /oname=launcher.new "${OUTPUT}\${EXE}"
    WriteUninstaller "$INSTDIR\uninstall.new"
    FileOpen $0 "$INSTDIR\data\game.new" w
    FileWriteUTF16LE /BOM $0 "$game"
    FileClose $0
    FileOpen $0 "$INSTDIR\active.new" w
    FileWrite $0 $slot
    FileClose $0
    ${If} ${Errors}
        !insertmacro Fail "Cannot write installation files. Check free space and permissions."
    ${EndIf}
    !insertmacro Replace "$INSTDIR\launcher.new" "$INSTDIR\$launcher"
    !insertmacro Replace "$INSTDIR\uninstall.new" "$INSTDIR\Uninstall.exe"
    ClearErrors
    ${If} $startShortcut == 1
        CreateShortcut "$SMPROGRAMS\$shortcutName.lnk" "$INSTDIR\$launcher"
        ${If} ${Errors}
            !insertmacro Fail "Could not create the Start menu shortcut. Check permissions and retry."
        ${EndIf}
    ${Else}
        ClearErrors
        ReadRegDWORD $0 HKCU "${ARP}" "StartMenuShortcut"
        ${If} ${Errors}
            ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
            ${If} $0 != ""
                !insertmacro RemoveFile "$SMPROGRAMS\$shortcutName.lnk"
            ${EndIf}
        ${ElseIf} $0 == 1
            !insertmacro RemoveFile "$SMPROGRAMS\$shortcutName.lnk"
        ${EndIf}
    ${EndIf}
    ClearErrors
    ${If} $desktopShortcut == 1
        CreateShortcut "$DESKTOP\$shortcutName.lnk" "$INSTDIR\$launcher"
        ${If} ${Errors}
            !insertmacro Fail "Could not create the Desktop shortcut. Check permissions and retry."
        ${EndIf}
    ${Else}
        ReadRegDWORD $0 HKCU "${ARP}" "DesktopShortcut"
        ${If} $0 == 1
            !insertmacro RemoveFile "$DESKTOP\$shortcutName.lnk"
        ${EndIf}
    ${EndIf}
    ClearErrors
    WriteRegDWORD HKCU "${ARP}" "DesktopShortcut" $desktopShortcut
    WriteRegDWORD HKCU "${ARP}" "StartMenuShortcut" $startShortcut
    WriteRegStr HKCU "${ARP}" "Publisher" "blackfigure0"
    WriteRegStr HKCU "${ARP}" "DisplayName" "${NAME}"
    WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\$launcher"
    WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${ARP}" "NoModify" 1
    WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
    ${If} ${Errors}
        !insertmacro Fail "Could not register the installation in Windows Installed apps."
    ${EndIf}
    !insertmacro Replace "$INSTDIR\data\game.new" "$INSTDIR\data\game.txt"
    !insertmacro Replace "$INSTDIR\active.new" "$INSTDIR\active.txt"
    !insertmacro RemoveFile "$INSTDIR\data\first-start.txt"
    !insertmacro Unlock
    SetErrorLevel 0
SectionEnd

Function un.onInit
    !insertmacro Prerequisites
FunctionEnd

Section "Uninstall"
    !insertmacro Lock
    !insertmacro RemoveFile "$INSTDIR\$launcher"
    StrCpy $slot A
    !insertmacro CleanSlot
    StrCpy $slot B
    !insertmacro CleanSlot
    !insertmacro RemoveFile "$INSTDIR\active.txt"
    !insertmacro RemoveFile "$INSTDIR\active.new"
    !insertmacro RemoveFile "$INSTDIR\launcher.new"
    !insertmacro RemoveFile "$INSTDIR\uninstall.new"
    !insertmacro RemoveFile "$INSTDIR\data\game.new"
    ReadRegDWORD $0 HKCU "${ARP}" "DesktopShortcut"
    ${If} $0 == 1
        !insertmacro RemoveFile "$DESKTOP\$shortcutName.lnk"
    ${EndIf}
    ClearErrors
    ReadRegDWORD $0 HKCU "${ARP}" "StartMenuShortcut"
    ${If} ${Errors}
    ${OrIf} $0 == 1
        !insertmacro RemoveFile "$SMPROGRAMS\$shortcutName.lnk"
    ${EndIf}
    !insertmacro RemoveFile "$INSTDIR\Uninstall.exe"
    DeleteRegKey HKCU "${ARP}"
    ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
    ${If} $0 != ""
        !insertmacro Fail "Could not remove the Installed apps registration."
    ${EndIf}
    !insertmacro Unlock
    SetErrorLevel 0
SectionEnd