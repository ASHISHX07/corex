#include "shared-memory.hpp"

#include <bit>
#include <cstdint>
#include <cstring>
#include <iostream>
#include <exception>

int main(int argc, char* argv[])
{
    if (argc != 2)
        return 1;

    try
    {
        constexpr std::size_t size = 16 * 1024 * 1024;

        corex::transport::configure_memory_lock_budget(size);

        corex::transport::SharedMemory shared(argv[1], size);

        const auto bytes = shared.bytes();

        static_assert(std::endian::native == std::endian::little);

        std::uint32_t value{};

        std::memcpy(&value, bytes.data(), sizeof(value));

        std::cout << "Address: "
                  << static_cast<const void*>(bytes.data()) << '\n';

        std::cout << "Capacity: " << bytes.size() << '\n';
        std::cout << "Value: " << value << '\n';

        constexpr std::uint32_t acknowledgment = 987654321;

        std::memcpy(bytes.data() + 4,
                    &acknowledgment,
                    sizeof(acknowledgment));
    }
    catch (const std::exception& e)
    {
        std::cerr << e.what() << '\n';
        return 1;
    }
}