<div align="center">

[![Dungeon Runners Reborn website](https://img.shields.io/badge/Dungeon_Runners_Reborn-Website-994618?style=for-the-badge&labelColor=39251A)](https://dungeonrunnersreborn.com/)
[![Dungeon Runners Community — Discord](https://img.shields.io/badge/Dungeon_Runners_Community-5865F2?style=for-the-badge&logo=discord&logoColor=white)](https://discord.gg/hpXWhuS9Yj)

</div>

# Dungeon Runners Server

Dungeon Runners server for Windows x64. The included executables bundle the .NET 11 runtime.

1. Download and extract **Code → Download ZIP**.
2. Extract `DungeonRunnersServer/Database/data.zip` into `DungeonRunnersServer/Database` and run `Server.exe`.
3. Set the `[AuthServer]` section in the client's `config/DungeonRunners.cfg`:

   ```ini
   [AuthServer]
   Address = 127.0.0.1
   Port = 2110
   ```

4. From the client directory: `.\DungeonRunners.exe ran_from_launcher`.

Accounts are created on first local login.

To rebuild the server, install the [**.NET 11 SDK**](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) for Windows x64 and run `DungeonRunnersServer/Build.exe`. The server uses C# 15. Windows x64 builds can use Rust for terrain sampling, navigation graphs and obstacle updates. A managed fallback is included.

See [Verification](verification/README.md) for the Rust CLI, regression tests, benchmarks and HP proofs.
