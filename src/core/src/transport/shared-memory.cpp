#include "shared-memory.hpp"

#include <cerrno>
#include <limits>
#include <algorithm>
#include <cstdio>
#include <stdexcept>
#include <system_error>

#if defined(_WIN32)
    #ifndef WIN32_LEAN_AND_MEAN
        #define WIN32_LEAN_AND_MEAN
    #endif
    #ifndef NOMINMAX
        #define NOMINMAX
    #endif
    #include <windows.h>

#elif defined(__linux__)
    #include <fcntl.h>
    #include <unistd.h>
    #include <sys/mman.h>
    #include <sys/stat.h>
    #include <sys/resource.h>

#else
    #error Unsupported platform
    
#endif

namespace corex::transport
{
    SharedMemory::SharedMemory(const std::string& name, std::size_t size) : _size { size }
    {
        if (size == 0 || size > static_cast<std::size_t>(std::numeric_limits<int>::max()))
            throw std::invalid_argument("[CORE] - Invalid mapping capacity " + std::to_string(size));

        if (name.empty() || name.find_first_not_of(
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
            "abcdefghijklmnopqrstuvwxyz"
            "0123456789-_") != std::string::npos)
            throw std::invalid_argument("[CORE] - Invalid mapping name " + name);

        #if defined(_WIN32)
        HANDLE mapping = OpenFileMappingA(FILE_MAP_WRITE, FALSE, name.c_str());

        if (!mapping)
            throw std::system_error(static_cast<int>(GetLastError()), std::system_category(), "OpenFileMappingA");
        
        void* data = MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0, size);
        const DWORD error = data ? ERROR_SUCCESS : GetLastError();
        CloseHandle(mapping);

        if (!data)
            throw std::system_error(static_cast<int>(error), std::system_category(), "MapViewOfFile");

        if (!VirtualLock(data, size))
        {
            const DWORD lock_error = GetLastError();
            UnmapViewOfFile(data);

            throw std::system_error(static_cast<int>(lock_error), std::system_category(), "VirtualLock");
        }

        #elif defined(__linux__)
        const std::string path = "/dev/shm/" + name;

        const int fd = open(path.c_str(), O_RDWR | O_CLOEXEC | O_NOFOLLOW);

        if (fd == -1)
            throw std::system_error(errno, std::generic_category(), "open");

        struct stat info{};

        if (fstat(fd, &info) == -1)
        {
            const int error = errno;
            close(fd);
            throw std::system_error(error, std::generic_category(), "fstat");
        }

        if (!S_ISREG(info.st_mode) || info.st_size != static_cast<off_t>(size))
        {
            close(fd);
            throw std::runtime_error("[CORE] - Unexpected shared-memory file or capacity.");
        }

        void* data = mmap(nullptr, size, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);

        const int error = data == MAP_FAILED ? errno : 0;

        close(fd);

        if (data == MAP_FAILED)
            throw std::system_error(error, std::generic_category(), "mmap");

        if (!data)
        {
            munmap(data, size);
            throw std::runtime_error("[CORE] - Unexpected null mapping address.");
        }

        if (mlock(data, size) != 0)
        {
            const int lock_error = errno;
            munmap(data, size);

            throw std::system_error(
                lock_error,
                std::generic_category(),
                "mlock");
        }
        #else
            #error Unsupported platform
        #endif
        _data = data;
    }

    SharedMemory::~SharedMemory() noexcept
    {
        #if defined(_WIN32)
            if (!UnmapViewOfFile(_data))
                std::fprintf(stderr, "[CORE] - UnmapViewOfFile failed: %lu\n", static_cast<unsigned long>(GetLastError()));
        #elif defined(__linux__)
            if (munmap(_data, _size) != 0)
                std::fprintf(stderr, "[CORE] - munmap failed: %d\n", errno);
        #else
            #error Unsupported platform
        #endif
    }

    void configure_memory_lock_budget(std::size_t locked_bytes)
    {
        if (locked_bytes == 0)
            throw std::invalid_argument("[CORE] - Invalid lock budget.");

        #if defined(_WIN32)
        constexpr std::size_t overhead = 4 * 1024 * 1024;

        if (locked_bytes > std::numeric_limits<std::size_t>::max() - overhead)
            throw std::overflow_error("[CORE] - Working-set size overflow.");

        const auto process = GetCurrentProcess();

        SIZE_T minimum{}, maximum{};

        if (!GetProcessWorkingSetSize(process, &minimum, &maximum))
            throw std::system_error(static_cast<int>(GetLastError()), std::system_category(), "GetProcessWorkingSetSize");

        const auto new_minimum = std::max(minimum, locked_bytes + overhead);
        const auto new_maximum = std::max(maximum, new_minimum);

        if ((new_minimum != minimum || new_maximum != maximum) && 
            !SetProcessWorkingSetSize(process, new_minimum, new_maximum)
        )
            throw std::system_error(static_cast<int>(GetLastError()), std::system_category(), "SetProcessWorkingSetSize");
        
        #elif defined(__linux__)
        static_assert(sizeof(rlim_t) >= sizeof(std::size_t));

        struct rlimit limit{};

        if (getrlimit(RLIMIT_MEMLOCK, &limit) != 0)
            throw std::system_error(errno, std::generic_category(), "getrlimit");

        const auto required = static_cast<rlim_t>(locked_bytes);

        if (limit.rlim_cur >= required)
            return;

        if (limit.rlim_max < required)
            throw std::runtime_error("[CORE] - Insufficient RLIMIT_MEMLOCK hard limit.");

        limit.rlim_cur = required;

        if (setrlimit(RLIMIT_MEMLOCK, &limit) != 0)
            throw std::system_error(errno, std::generic_category(), "setrlimit");

        #else
            #error Unsupported platform
        #endif
    }
}