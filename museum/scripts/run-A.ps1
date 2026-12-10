# Launch the BepInEx test copy A of Two Point Museum (Steam must be running).
$env:SteamAppId = '2185060'
Start-Process -FilePath 'D:\tpm-coop-test\A\TPM.exe' -WorkingDirectory 'D:\tpm-coop-test\A'
