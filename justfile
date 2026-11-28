# 版本号统一在仓库根目录的 .env。
# just build_windows / just build_android / just clean

# just 会把 PowerShell 7 的 PSModulePath 传给 5.1，这里重置为系统模块路径。
set windows-shell := ["powershell.exe", "-NoLogo", "-NoProfile", "-Command", '$env:PSModulePath = "$env:SystemRoot\system32\WindowsPowerShell\v1.0\Modules";']

# 构建 Windows 安装包；额外参数透传给脚本
[windows]
build_windows *args:
    @.\Windows\installer\build-installer.ps1 {{args}}

# 构建 Android release APK
[windows]
build_android:
    @cd Android; .\gradlew.bat :app:assembleRelease

# 删除构建产物
[windows]
clean:
    @Remove-Item -Recurse -Force -ErrorAction SilentlyContinue .build, Android\.gradle, Android\.kotlin; Get-ChildItem Windows -Recurse -Directory -Include bin,obj -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue