#include "corex/console-market-data-consumer.hpp"
#include "corex/engine.hpp"

#include <csignal>
#include <cstdlib>
#include <exception>
#include <thread>
#include <iostream>
#include <array>
#include <chrono>

#if defined(_WIN32)
    #include <windows.h>
#elif defined(__linux__)
    #include <cerrno>
    #include <unistd.h>
#else
    #error Unsupported Platform
#endif

namespace
{
    void watch_gateway() noexcept
    {
        char byte;

#if defined(_WIN32)
        HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
        DWORD count = 0;

        while (ReadFile(input, &byte, 1, &count, nullptr) && count != 0)
        {
        }
#elif defined(__linux__)
        for (;;)
        {
            const auto n = ::read(STDIN_FILENO, &byte, 1);

            if (n > 0 || (n < 0 && errno == EINTR))
                continue;

            break;
        }
#else
        #error Unsupported Platform
#endif
        // The gateway keeps its writer open until the engine exits.
        std::_Exit(3);
    }
}

int main(int argc, char** argv)
{
    if (argc != 2 || !argv[1][0])
    {
        std::cerr << "[CORE] - Start Corex.Gateway to launch the engine.\n";
        return 2;
    }

    // Gateway coordinates graceful shutdown.
    std::signal(SIGINT, SIG_IGN);

    try
    {
        std::thread(watch_gateway).detach();

        corex::Engine engine { argv[1] };

        corex::upstox::ConsoleMarketDataConsumer console {std::chrono::milliseconds { 1000 }, 8};
        std::array<corex::upstox::IMarketDataConsumer*, 1> consumers { &console };

        // Order listeners are registered here when a strategy has one:
        // std::array<corex::orders::IOrderListener*, 1> listeners { &strategy };
        // engine.run(consumers, listeners);
        engine.run(consumers);

        return 0;
    }
    catch (const std::exception& error)
    {
        std::cerr << "[CORE] - " << error.what() << '\n';
        return 1;
    }
}