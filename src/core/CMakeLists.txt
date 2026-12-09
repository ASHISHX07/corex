find_package(Protobuf CONFIG REQUIRED)

add_library(corex_core STATIC
    src/transport/shared-memory.cpp
    # src/math/statistics.cpp
)

target_include_directories(corex_core PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
    ${CMAKE_CURRENT_BINARY_DIR}
)

target_link_libraries(corex_core PUBLIC
    protobuf::libprotobuf
)

protobuf_generate(
    TARGET corex_core
    LANGUAGE cpp
    APPEND_PATH
    PROTOS "${PROJECT_SOURCE_DIR}/config/UpstoxMarketDataFeed.proto"
)

target_compile_features(corex_core PUBLIC cxx_std_23)

add_executable(corex
    src/main.cpp    
)

target_link_libraries(corex PRIVATE corex_core)
