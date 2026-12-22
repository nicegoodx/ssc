param([string]$SdkRoot=$env:ANDROID_HOME)
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root 'apk-build'
$bt = Join-Path $SdkRoot 'build-tools\35.0.0'
$android = Join-Path $SdkRoot 'platforms\android-35\android.jar'
if (Test-Path "$SdkRoot\android-15\aapt2.exe") { $bt = "$SdkRoot\android-15"; $android = "$SdkRoot\android-35\android.jar" }
$zxing="$SdkRoot\zxing.jar"
if (!(Test-Path $zxing)){
    $zxing="$build\zxing.jar"
}
$env:Path="$env:JAVA_HOME\bin;$env:Path"
foreach ($folder in 'classes','assets','dex'){
  New-Item -ItemType Directory -Path "$build\$folder" -Force | Out-Null
}
if (!(Test-Path $zxing)) {
  Invoke-WebRequest 'https://repo.maven.apache.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar' -OutFile $zxing
}
Copy-Item -LiteralPath "$PSScriptRoot\index.html" -Destination "$build\assets"
Get-ChildItem "$root\peer" -File | Copy-Item -Destination "$build\assets"
Copy-Item "$PSScriptRoot\ZXing-LICENSE.txt" -Destination "$build\assets"
function Invoke-Checked([string]$exe) {
  & $exe @args
  if ($LASTEXITCODE -ne 0) {throw "$exe failed ($LASTEXITCODE)"}
}
Invoke-Checked "$bt\aapt2.exe" compile --dir "$PSScriptRoot\res" -o "$build\res.zip"
Invoke-Checked "$bt\aapt2.exe" link -o "$build\base.apk" -I $android --manifest "$PSScriptRoot\AndroidManifest.xml" -A "$build\assets" "$build\res.zip"
$files = (Get-ChildItem "$PSScriptRoot\*.java").FullName
Invoke-Checked 'javac.exe' -encoding UTF-8 -source 8 -target 8 '-Xlint:-options' -classpath "$android;$zxing" -d "$build\classes" @files
Invoke-Checked 'jar.exe' cf "$build\app.jar" -C "$build\classes" .
Invoke-Checked 'java.exe' -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --min-api 29 --lib $android --output "$build\dex" "$build\app.jar" $zxing
Invoke-Checked 'jar.exe' uf "$build\base.apk" -C "$build\dex" classes.dex
Invoke-Checked "$bt\zipalign.exe" -f 4 "$build\base.apk" "$build\aligned.apk"
$key = "$build\local.p12"
$password = "$build\password.txt"
if (!(Test-Path $key)){
  [IO.File]::WriteAllText($password,[guid]::NewGuid().ToString('N'))
  Invoke-Checked 'keytool.exe' -genkeypair -keystore $key '-storepass:file' $password -keyalg RSA -keysize 3072 -alias suishouchuan -validity 10000 -dname 'CN=Suishouchuan Local Build'
}
Invoke-Checked 'java.exe' -jar "$bt\lib\apksigner.jar" sign --ks $key --ks-pass "file:$password" --out "$build\direct.apk" "$build\aligned.apk"
Invoke-Checked 'java.exe' -jar "$bt\lib\apksigner.jar" verify --verbose "$build\direct.apk"
Invoke-Checked "$bt\aapt2.exe" dump badging "$build\direct.apk" | Select-Object -First 14
