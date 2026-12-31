@echo off
rem Builds, checks the database migration matches the code, and runs every test.
rem Everything goes to build-log.txt.
cd /d "%~dp0"
echo STARTED %DATE% %TIME% > build-log.txt
dotnet build EventBooking.slnx -nologo -v q >> build-log.txt 2>&1
echo BUILD_EXIT=%ERRORLEVEL% >> build-log.txt

echo ---- migration check ---- >> build-log.txt
dotnet tool restore >> build-log.txt 2>&1
dotnet ef migrations has-pending-model-changes --project src\EventBooking.Infrastructure --startup-project src\EventBooking.Api --no-build >> build-log.txt 2>&1
echo MIGRATION_CHECK_EXIT=%ERRORLEVEL% >> build-log.txt

echo ---- docker ---- >> build-log.txt
docker info --format "{{.ServerVersion}}" >> build-log.txt 2>&1
echo DOCKER_EXIT=%ERRORLEVEL% >> build-log.txt

echo ---- tests ---- >> build-log.txt
dotnet test EventBooking.slnx -nologo --no-build --logger "console;verbosity=normal" >> build-log.txt 2>&1
echo TEST_EXIT=%ERRORLEVEL% >> build-log.txt
echo DONE %DATE% %TIME% >> build-log.txt
