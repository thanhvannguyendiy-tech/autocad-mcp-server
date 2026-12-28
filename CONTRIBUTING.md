# Contributing

Thank you for contributing to **autocad-mcp-server**!

## Setup & Checks
```bash
cd mcp-server
npm install
node --check server.js && node --check bridge-client.js
npm test
```

Optional C# bridge build (Windows + AutoCAD 2022–2024):
```powershell
powershell -ExecutionPolicy Bypass -File .\bridge-dotnet\build.ps1 -AutoCADVersion 2022
```

## Rules
- Keep zero Civil 3D / AEC dependencies (`accoremgd.dll`, `acdbmgd.dll`, `acmgd.dll` only).
- Never commit `.dwg`, `.dll`, `.pdb`, `node_modules/`, credentials, or machine-specific paths.
- Update `mcp-server/test-protocol.mjs` and `README.md` when adding or changing tools.
