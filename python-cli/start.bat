@echo off
chcp 65001 >nul
echo ========================================
echo   猫眼排片监控 - 蜘蛛侠
echo ========================================
echo.
cd /d "%~dp0"
python --version >nul 2>&1
if errorlevel 1 (
    echo [错误] 未找到 Python
    pause
    exit /b 1
)
echo 正在检查依赖...
pip install requests -q -i https://pypi.tuna.tsinghua.edu.cn/simple
echo.
echo 启动监控...
echo.
python monitor_maoyan.py
pause
