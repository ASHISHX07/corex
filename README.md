# CoreX

CoreX is an algorithmic trading project for Indian markets, built with a C# gateway and a C++ core.

## Prerequisites

- Git
- .NET 11 SDK
- CMake 4.3.1 or newer
- Ninja
- GCC with C++23 support
- Protobuf C++ development package
- Python 3.10 or newer
- An Upstox API app and the CoreX credential values for more info [contact here.](ashishsindhav02@outlook.com)

## Get started

Clone the repository and enter its directory:

```sh
git clone https://github.com/ASHISHX07/corex.git
cd corex
```

Copy `config/user-credentials.example.json` to `config/user-credentials.json`, then fill in `CoreXClientKey`, `BrokerAppId`, and `BrokerAppSecret`.

Build the C++ core and start the gateway:

```sh
cmake --preset debug
cmake --build --preset debug
dotnet run --project src/platform/CoreX.Gateway/CoreX.Gateway.csproj
```

The gateway starts the C++ engine and streams Upstox market data. The core exposes market-data and order interfaces to strategies. Order commands currently use a simulated adapter.

## Contributing

Create a branch for your changes, build the project using the steps above, and open a pull request against `main`.
