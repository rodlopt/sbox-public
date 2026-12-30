// SPIRV-Tools' optimizer for Borealis (DeviceOptions.SpecializeShader): set specialization constants, freeze them and remove
// what they switch off.
#include "spirv-tools/optimizer.hpp"
#include <cstdlib>
#include <cstring>
#include <unordered_map>
#include <vector>

extern "C" __attribute__((visibility("default"))) int spirv_specialize(const uint32_t* words, size_t count, const uint32_t* ids, const uint32_t* values, int constants, int optimize, uint32_t** out, size_t* outCount)
{
	// Each constant's value as the bits its type is made of; a bool takes 0 or 1
	std::unordered_map<uint32_t, std::vector<uint32_t>> defaults;
	for (int i = 0; i < constants; i++) defaults[ids[i]] = { values[i] };

	// The second word is the version: shaders for Vulkan 1.3 are newer than what 1.1 knows
	spvtools::Optimizer optimizer(count > 1 && words[1] > 0x10400 ? SPV_ENV_VULKAN_1_3 : SPV_ENV_VULKAN_1_1_SPIRV_1_4);
	optimizer.RegisterPass(spvtools::CreateSetSpecConstantDefaultValuePass(defaults))
		.RegisterPass(spvtools::CreateFreezeSpecConstantValuePass())
		.RegisterPass(spvtools::CreateFoldSpecConstantOpAndCompositePass())
		.RegisterPass(spvtools::CreateUnifyConstantPass());
	if (optimize) optimizer.RegisterPerformancePasses();
	else optimizer.RegisterPass(spvtools::CreateDeadBranchElimPass()).RegisterPass(spvtools::CreateAggressiveDCEPass()).RegisterPass(spvtools::CreateCFGCleanupPass());

	spvtools::OptimizerOptions options;
	options.set_run_validator(false);
	// OpSource names the language it was written in, and one newer than the optimizer fails to parse: say it is unknown
	std::vector<uint32_t> source(words, words + count), result;
	for (size_t i = 5; i + 1 < count && source[i] >> 16 != 0; i += source[i] >> 16)
		if ((source[i] & 0xffff) == 3) source[i + 1] = 0;

	if (!optimizer.Run(source.data(), count, &result, options)) return 0;

	*outCount = result.size();
	*out = static_cast<uint32_t*>(malloc(result.size() * 4));
	memcpy(*out, result.data(), result.size() * 4);
	return 1;
}

extern "C" __attribute__((visibility("default"))) void spirv_free(uint32_t* words) { free(words); }
