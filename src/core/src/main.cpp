#include <iostream>
#include <filesystem>
#include <cstdint>
#include <cstring>
#include <memory>
#include <bit>

#ifdef _WIN32
    #define WIN32_LEAN_AND_MEAN
    #define NOMINMAX
    #include <windows.h>
#else
    #include <fcntl.h>
    #include <unistd.h>
    #include <sys/mman.h>
    #include <sys/stat.h>
#endif

int main(int argc, char* argv[])
{
    if (argc != 2)
    {
        std::cerr << "Expected shared memory path.\n";
        return 1;
    }

    constexpr std::size_t size = 4096;

    const std::filesystem::path path(argv[1]);

#ifdef _WIN32

    HANDLE file = CreateFileW(
        path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);

    if (file == INVALID_HANDLE_VALUE)
        return 1;

    LARGE_INTEGER length{};

    if (!GetFileSizeEx(file, &length) ||
        length.QuadPart != size)
    {
        CloseHandle(file);
        return 1;
    }

    HANDLE mapping = CreateFileMappingW(
        file, nullptr, PAGE_READONLY, 0, 0, nullptr);

    CloseHandle(file);

    if (!mapping)
        return 1;

    void* data = MapViewOfFile(
        mapping, FILE_MAP_READ, 0, 0, size);

    CloseHandle(mapping);

    if (!data)
        return 1;

    auto unmap = [](void* ptr) noexcept
    {
        UnmapViewOfFile(ptr);
    };

#else

    int fd = open(path.c_str(), O_RDONLY | O_CLOEXEC);

    if (fd == -1)
        return 1;

    struct stat info{};

    if (fstat(fd, &info) == -1 ||
        !S_ISREG(info.st_mode) ||
        info.st_size != size)
    {
        close(fd);
        return 1;
    }

    void* data = mmap(
        nullptr, size, PROT_READ, MAP_SHARED, fd, 0);

    close(fd);

    if (data == MAP_FAILED)
        return 1;

    if (data == nullptr)
    {
        munmap(data, size);
        return 1;
    }

    auto unmap = [](void* ptr) noexcept
    {
        munmap(ptr, size);
    };

#endif

    // RAII ownership of the mapped view.
    std::unique_ptr<void, decltype(unmap)> view(data, unmap);

    static_assert(std::endian::native == std::endian::little);

    std::uint32_t value{};

    std::memcpy(&value, view.get(), sizeof(value));

    std::cout << "Address: " << view.get() << '\n';
    std::cout << "Value: " << value << '\n';

    return 0;
}