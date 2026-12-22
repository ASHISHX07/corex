#pragma once

#include "corex/market-data-consumer.hpp"

#include <span>
#include <string>

namespace corex
{
    void run_engine(const std::string& directory_name, std::span<upstox::IMarketDataConsumer* const> consumers = {});
}