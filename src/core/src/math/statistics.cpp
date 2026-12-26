#include <corex/math.hpp>

double CoreX::Math::getPcr(int putOi, int callOi)
{
    return static_cast<double>(putOi) / callOi;
}