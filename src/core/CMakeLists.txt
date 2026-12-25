find_package(Protobuf CONFIG REQUIRED)
find_package(Python3 3.10 REQUIRED COMPONENTS Interpreter)
find_package(Threads REQUIRED)

set(LAYOUT_SCRIPT "${PROJECT_SOURCE_DIR}/scripts/mapping.py")
set(LAYOUT_SOURCE "${PROJECT_SOURCE_DIR}/shared/contracts/transport.layout")
set(ORDER_LAYOUT_SOURCE "${PROJECT_SOURCE_DIR}/shared/contracts/order.layout")
set(LAYOUT_DIR "${PROJECT_SOURCE_DIR}/shared/generated")
set(LAYOUT_HEADER "${LAYOUT_DIR}/transport-layout.hpp")
set(ORDER_LAYOUT_HEADER "${LAYOUT_DIR}/order-layout.hpp")

add_custom_command(
    OUTPUT "${LAYOUT_HEADER}" "${ORDER_LAYOUT_HEADER}"
    COMMAND "${Python3_EXECUTABLE}" "${LAYOUT_SCRIPT}" cpp
    DEPENDS "${LAYOUT_SCRIPT}" "${LAYOUT_SOURCE}" "${ORDER_LAYOUT_SOURCE}"
    VERBATIM
)

add_library(corex_core STATIC
    src/memory/shared-memory.cpp
    src/engine/engine.cpp
    src/orders/order-client.cpp
    src/types/upstox-feed-parser.cpp
    src/types/upstox-market-data.cpp
    "${LAYOUT_HEADER}"
    "${ORDER_LAYOUT_HEADER}"
    # src/math/statistics.cpp
)

target_include_directories(corex_core PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
    ${CMAKE_CURRENT_BINARY_DIR}
    "${LAYOUT_DIR}"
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
    src/strategies/console-market-data-consumer.cpp
)

target_link_libraries(corex PRIVATE
    corex_core
    Threads::Threads
)
