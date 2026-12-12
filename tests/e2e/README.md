# End-to-end tests

They run the real desktop code against a simulated phone, over a local relay and a stand-in for Bluetooth. The test copy has its own data and ports, so it stays apart from an installed Sefirah.

They need Windows, the .NET 10 SDK in `artifacts\toolchain\dotnet`, and Python with `cryptography`, `websockets` and `pillow`.

```powershell
dotnet build relay -c Release
python tests\e2e\build_desktop.py
python tests\e2e\run.py           # connections, and changing between them
python tests\e2e\run.py calls
python tests\e2e\run.py photos
python tests\e2e\run.py images    # clipboard images over a slow Bluetooth link
python tests\e2e\run.py 60        # drops the connection 60 times
```

`python tests\e2e\screenshots.py` makes the screenshots of the README, with made-up people and pictures.

`build_desktop.py` patches its copy of the source by exact text, so it fails with the name of the file when such a line has changed.
