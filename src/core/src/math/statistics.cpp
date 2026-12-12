#include <corex/math.hpp>

double corex::Math::getPcr(int putOi, int callOi)
{
    return static_cast<double>(putOi) / callOi;
}