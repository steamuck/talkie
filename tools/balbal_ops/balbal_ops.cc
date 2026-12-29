// The two operators of the fast balbal-v2-manas graph for Windows and AVX2.
// Derived from inference/kernels/pkm_read.cc and relpos.cc of https://github.com/erayyap/balbal,
// Copyright 2026 Eray Yapagci, Apache License 2.0. Changed for Talkie: only the operators of the full graph with 8 bit
// rows are left, the loops are written for AVX2 instead of AVX-512, and it compiles with Visual C++ (see build.ps1).
//
// PkmReadQ8: reads a product key memory. For each frame t and head h
//   scores of side 0 and 1 = q[t,h,side,:] . keys[h,side,s,:]; the best K of each side; the best K of their K*K sums;
//   out[t,:] += sum_k softmax(sum * inv_temp[h])_k * scales[row] * values_q[row,:],   row = left * S + right
//   inputs: query [1,T,H,2,D], keys [H,2,S,D], values_q int8 [N,V], scales [N], inv_temp [H]; attribute top_k; output [1,T,V]
// RelPosScore: out[0,h,i,j] = (ac[0,h,i,j] + bd[0,h,i, j - i + T - 1]) / div
#define ORT_API_MANUAL_INIT
#include <onnxruntime_cxx_api.h>
#undef ORT_API_MANUAL_INIT
#include <algorithm>
#include <cmath>
#include <cstring>
#include <immintrin.h>
#include <mutex>
#include <vector>

namespace {

constexpr int64_t Frames = 3;   // frames per register tile: 3 * 4 accumulators, one row of keys and one factor fit into 16 registers
constexpr int64_t Keys = 32;    // keys per register tile
constexpr int64_t Block = 12;   // frames per parallel task

struct Memory {
    const float *q, *keys, *scales, *inv_temp;   // keys turned to [H, 2, D, SP], SP = S rounded up to Keys
    const int8_t* values;
    float* out;
    int64_t T, H, S, D, V, K, SP;
};

float smallest(const float* v, int64_t n) {
    float m = v[0];
    int64_t i = 0;
    if (n >= 8) {
        __m256 a = _mm256_loadu_ps(v);
        for (i = 8; i + 8 <= n; i += 8) a = _mm256_min_ps(a, _mm256_loadu_ps(v + i));
        __m128 b = _mm_min_ps(_mm256_castps256_ps128(a), _mm256_extractf128_ps(a, 1));
        b = _mm_min_ps(b, _mm_movehl_ps(b, b));
        m = _mm_cvtss_f32(_mm_min_ss(b, _mm_shuffle_ps(b, b, 1)));
    }
    for (; i < n; ++i) m = std::min(m, v[i]);
    return m;
}

int64_t weakest(const float* v, int64_t n) {
    const float m = smallest(v, n);
    int64_t i = 0;
    while (i + 1 < n && v[i] != m) ++i;
    return i;
}

// The best k of x[0..n), highest first.
void best(const float* x, int64_t n, int64_t k, int32_t* ids, float* vals) {
    for (int64_t i = 0; i < k; ++i) { vals[i] = x[i]; ids[i] = int32_t(i); }
    int64_t at = weakest(vals, k);
    float low = vals[at];
    auto take = [&](int64_t i) {
        if (x[i] <= low) return;
        vals[at] = x[i]; ids[at] = int32_t(i);
        at = weakest(vals, k); low = vals[at];
    };
    int64_t i = k;
    for (; i + 8 <= n; i += 8) {
        int hits = _mm256_movemask_ps(_mm256_cmp_ps(_mm256_loadu_ps(x + i), _mm256_set1_ps(low), _CMP_GT_OQ));
        for (int l = 0; hits; ++l, hits >>= 1) if (hits & 1) take(i + l);
    }
    for (; i < n; ++i) take(i);
    for (int64_t a = 1; a < k; ++a) {
        const float v = vals[a]; const int32_t d = ids[a]; int64_t b = a - 1;
        while (b >= 0 && vals[b] < v) { vals[b + 1] = vals[b]; ids[b + 1] = ids[b]; --b; }
        vals[b + 1] = v; ids[b + 1] = d;
    }
}

// scores[t, s] = q[t, :] . keys[:, s] for Frames rows of q that lie `step` floats apart
void score(const float* q, int64_t step, const float* keys, int64_t D, int64_t SP, float* scores) {
    for (int64_t s = 0; s < SP; s += Keys) {
        __m256 a[Frames][4];
        for (auto& r : a) for (auto& v : r) v = _mm256_setzero_ps();
        for (int64_t d = 0; d < D; ++d) {
            const float* k = keys + d * SP + s;
            const __m256 k0 = _mm256_loadu_ps(k), k1 = _mm256_loadu_ps(k + 8), k2 = _mm256_loadu_ps(k + 16), k3 = _mm256_loadu_ps(k + 24);
            for (int64_t t = 0; t < Frames; ++t) {
                const __m256 f = _mm256_broadcast_ss(q + t * step + d);
                a[t][0] = _mm256_fmadd_ps(f, k0, a[t][0]); a[t][1] = _mm256_fmadd_ps(f, k1, a[t][1]);
                a[t][2] = _mm256_fmadd_ps(f, k2, a[t][2]); a[t][3] = _mm256_fmadd_ps(f, k3, a[t][3]);
            }
        }
        for (int64_t t = 0; t < Frames; ++t) for (int64_t i = 0; i < 4; ++i) _mm256_storeu_ps(scores + t * SP + s + i * 8, a[t][i]);
    }
}

void read(void* data, size_t block) {
    const Memory& j = *static_cast<const Memory*>(data);
    const int64_t H = j.H, S = j.S, D = j.D, V = j.V, K = j.K, SP = j.SP, step = H * 2 * D;
    const int64_t first = int64_t(block) * Block, n = std::min(Block, j.T - first);
    thread_local std::vector<float> scores, top, w, sums, query;
    thread_local std::vector<int32_t> ids, pairs;
    scores.resize(Block * SP); top.resize(2 * Block * K); ids.resize(2 * Block * K); w.resize(K); sums.resize(K); pairs.resize(K);
    query.assign(Block * step, 0.f);
    std::memcpy(query.data(), j.q + first * step, sizeof(float) * n * step);
    std::memset(j.out + first * V, 0, sizeof(float) * n * V);
    for (int64_t h = 0; h < H; ++h) {
        for (int64_t side = 0; side < 2; ++side) {
            for (int64_t t = 0; t < n; t += Frames) score(query.data() + t * step + (h * 2 + side) * D, step, j.keys + (h * 2 + side) * D * SP, D, SP, scores.data() + t * SP);
            for (int64_t t = 0; t < n; ++t) best(scores.data() + t * SP, S, K, ids.data() + (side * Block + t) * K, top.data() + (side * Block + t) * K);
        }
        for (int64_t t = 0; t < n; ++t) {
            const float *l = top.data() + t * K, *r = top.data() + (Block + t) * K;
            const int32_t *li = ids.data() + t * K, *ri = ids.data() + (Block + t) * K;
            // Both lists are sorted, so a row can stop at the first sum that is too low.
            int64_t m = 0, at = 0; float low = -INFINITY;
            for (int64_t a = 0; a < K; ++a) {
                if (m == K && l[a] + r[0] <= low) break;
                for (int64_t c = 0; c < K; ++c) {
                    const float x = l[a] + r[c];
                    const int32_t row = int32_t(int64_t(li[a]) * S + ri[c]);
                    if (m < K) { sums[m] = x; pairs[m] = row; if (++m == K) { at = weakest(sums.data(), K); low = sums[at]; } continue; }
                    if (x <= low) break;
                    sums[at] = x; pairs[at] = row;
                    at = weakest(sums.data(), K); low = sums[at];
                }
            }
            float highest = -INFINITY, sum = 0;
            for (int64_t k = 0; k < K; ++k) highest = std::max(highest, sums[k]);
            for (int64_t k = 0; k < K; ++k) sum += w[k] = std::exp((sums[k] - highest) * j.inv_temp[h]);
            for (int64_t k = 0; k < K; ++k) for (int64_t o = 0; o < V; o += 64) _mm_prefetch(reinterpret_cast<const char*>(j.values + int64_t(pairs[k]) * V + o), _MM_HINT_T0);
            float* o = j.out + (first + t) * V;
            for (int64_t k = 0; k < K; ++k) {
                const int8_t* v = j.values + int64_t(pairs[k]) * V;
                const float f = w[k] / sum * j.scales[pairs[k]];
                const __m256 ff = _mm256_set1_ps(f);
                int64_t i = 0;
                for (; i + 8 <= V; i += 8)
                    _mm256_storeu_ps(o + i, _mm256_fmadd_ps(ff, _mm256_cvtepi32_ps(_mm256_cvtepi8_epi32(_mm_loadl_epi64(reinterpret_cast<const __m128i*>(v + i)))), _mm256_loadu_ps(o + i)));
                for (; i < V; ++i) o[i] += f * float(v[i]);
            }
        }
    }
}

struct MemoryKernel {
    int64_t top_k;
    const float* source = nullptr;   // the keys never change, so they are turned once
    std::vector<float> turned;
    std::mutex gate;
    MemoryKernel(const OrtApi&, const OrtKernelInfo* info) { top_k = Ort::ConstKernelInfo(info).GetAttribute<int64_t>("top_k"); }
    void Compute(OrtKernelContext* context) {
        Ort::KernelContext ctx(context);
        auto q = ctx.GetInput(0), keys = ctx.GetInput(1), values = ctx.GetInput(2), scales = ctx.GetInput(3), temp = ctx.GetInput(4);
        const auto qs = q.GetTensorTypeAndShapeInfo().GetShape(), ks = keys.GetTensorTypeAndShapeInfo().GetShape(), vs = values.GetTensorTypeAndShapeInfo().GetShape();
        if (qs.size() != 5 || qs[0] != 1 || qs[3] != 2 || ks.size() != 4 || ks[0] != qs[2] || ks[1] != 2 || ks[3] != qs[4] || vs.size() != 2 || vs[0] < ks[2] * ks[2] || top_k < 1 || top_k > ks[2]
            || scales.GetTensorTypeAndShapeInfo().GetElementCount() != size_t(vs[0]) || temp.GetTensorTypeAndShapeInfo().GetElementCount() != size_t(qs[2]))
            ORT_CXX_API_THROW("PkmReadQ8: bad shapes", ORT_INVALID_ARGUMENT);
        const int64_t T = qs[1], H = qs[2], S = ks[2], D = qs[4], SP = (S + Keys - 1) / Keys * Keys;
        const float* k = keys.GetTensorData<float>();
        {
            std::lock_guard<std::mutex> lock(gate);
            if (k != source) {
                turned.assign(H * 2 * SP * D, 0.f);
                for (int64_t hs = 0; hs < H * 2; ++hs) for (int64_t s = 0; s < S; ++s) for (int64_t d = 0; d < D; ++d) turned[(hs * D + d) * SP + s] = k[(hs * S + s) * D + d];
                source = k;
            }
        }
        const std::vector<int64_t> shape{1, T, vs[1]};
        Memory j{q.GetTensorData<float>(), turned.data(), scales.GetTensorData<float>(), temp.GetTensorData<float>(), values.GetTensorData<int8_t>(),
                 ctx.GetOutput(0, shape.data(), shape.size()).GetTensorMutableData<float>(), T, H, S, D, vs[1], top_k, SP};
        if (T) ctx.ParallelFor(read, size_t((T + Block - 1) / Block), 0, &j);
    }
};

struct MemoryOp : Ort::CustomOpBase<MemoryOp, MemoryKernel> {
    void* CreateKernel(const OrtApi& api, const OrtKernelInfo* info) const { return new MemoryKernel(api, info); }
    const char* GetName() const { return "PkmReadQ8"; }
    const char* GetExecutionProviderType() const { return "CPUExecutionProvider"; }
    size_t GetInputTypeCount() const { return 5; }
    ONNXTensorElementDataType GetInputType(size_t i) const { return i == 2 ? ONNX_TENSOR_ELEMENT_DATA_TYPE_INT8 : ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT; }
    size_t GetOutputTypeCount() const { return 1; }
    ONNXTensorElementDataType GetOutputType(size_t) const { return ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT; }
};

struct Shift { const float *ac, *bd; float div, *out; int64_t T; };

void row(void* data, size_t r) {   // one task = one row of one head
    const Shift& j = *static_cast<const Shift*>(data);
    const int64_t T = j.T, h = int64_t(r) / T, i = int64_t(r) % T;
    const float *a = j.ac + (h * T + i) * T, *b = j.bd + (h * T + i) * (2 * T - 1) + (T - 1 - i);
    float* o = j.out + (h * T + i) * T;
    const __m256 d = _mm256_set1_ps(j.div);
    int64_t k = 0;
    for (; k + 8 <= T; k += 8) _mm256_storeu_ps(o + k, _mm256_div_ps(_mm256_add_ps(_mm256_loadu_ps(a + k), _mm256_loadu_ps(b + k)), d));
    for (; k < T; ++k) o[k] = (a[k] + b[k]) / j.div;
}

struct ShiftKernel {
    ShiftKernel(const OrtApi&, const OrtKernelInfo*) {}
    void Compute(OrtKernelContext* context) {
        Ort::KernelContext ctx(context);
        auto ac = ctx.GetInput(0), bd = ctx.GetInput(1), div = ctx.GetInput(2);
        const auto as = ac.GetTensorTypeAndShapeInfo().GetShape(), bs = bd.GetTensorTypeAndShapeInfo().GetShape();
        if (as.size() != 4 || bs.size() != 4 || as[0] != 1 || bs[0] != 1 || as[1] != bs[1] || as[2] != as[3] || bs[2] != as[2] || bs[3] != 2 * as[2] - 1 || div.GetTensorTypeAndShapeInfo().GetElementCount() != 1)
            ORT_CXX_API_THROW("RelPosScore: bad shapes", ORT_INVALID_ARGUMENT);
        Shift j{ac.GetTensorData<float>(), bd.GetTensorData<float>(), div.GetTensorData<float>()[0], ctx.GetOutput(0, as.data(), as.size()).GetTensorMutableData<float>(), as[2]};
        if (as[1] * as[2]) ctx.ParallelFor(row, size_t(as[1] * as[2]), 0, &j);
    }
};

struct ShiftOp : Ort::CustomOpBase<ShiftOp, ShiftKernel> {
    void* CreateKernel(const OrtApi& api, const OrtKernelInfo* info) const { return new ShiftKernel(api, info); }
    const char* GetName() const { return "RelPosScore"; }
    const char* GetExecutionProviderType() const { return "CPUExecutionProvider"; }
    size_t GetInputTypeCount() const { return 3; }
    ONNXTensorElementDataType GetInputType(size_t) const { return ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT; }
    size_t GetOutputTypeCount() const { return 1; }
    ONNXTensorElementDataType GetOutputType(size_t) const { return ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT; }
};

}  // namespace

extern "C" __declspec(dllexport) OrtStatus* ORT_API_CALL RegisterCustomOps(OrtSessionOptions* options, const OrtApiBase* api_base) {
    Ort::InitApi(api_base->GetApi(ORT_API_VERSION));
    static Ort::CustomOpDomain domain{"balbal"};
    static MemoryOp memory;
    static ShiftOp shift;
    static std::once_flag once;
    try {
        std::call_once(once, [] { domain.Add(&memory); domain.Add(&shift); });
        Ort::UnownedSessionOptions(options).Add(domain);
    } catch (const Ort::Exception& e) {
        return Ort::GetApi().CreateStatus(ORT_FAIL, e.what());
    }
    return nullptr;
}
