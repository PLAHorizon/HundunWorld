// RigLogic 探针（P2-0 / P2-1 共用）——只做三件事：读 DNA 头、按名字设控制、把关节输出落 CSV。
// 为什么不用 Python 绑定：SWIG + Python dev 头是额外依赖，先用 C++ 把「能不能跑」这件事钉死，
// Python 侧只做编排（Tools/RigLogicAbProbe.py）。
//
// 编译（见 docs/MetaHuman_RigLogic对接_A-B方案_2026-12-06.md §4）：
//   cl /std:c++17 /EHsc /O2 /utf-8 /I include Tools\riglogic_probe.cpp /Fe:<out>.exe /link <build>\riglogic413_2_9.lib
//
// 用法：
//   rigprobe --dna <path> --header                    读头、打印计数与关节输出步长
//   rigprobe --dna <path> --names                     打印 GUI/raw 控制名（带索引）
//   rigprobe --dna <path> --set "CTRL_L_eye_blink.ty=0.5" --out joints.csv
//   rigprobe --dna <path> --setfile inputs.txt --out joints.csv
//   rigprobe --dna <path> --sweep                  逐条 GUI/raw 控制取极值，输出每条驱动的骨清单
//   inputs.txt 每行 `name=value`；可选前缀 gui:/raw: 消除同名歧义。

#include <riglogic/RigLogic.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <chrono>
#include <cstring>
#include <fstream>
#include <iostream>
#include <map>
#include <string>
#include <vector>

namespace {

struct Args {
    std::string dna;
    std::string out;
    std::string setfile;
    std::vector<std::string> sets;
    bool header = false;
    bool names = false;
    bool sweep = false;
    int lod = 0;
    int bench = 0;
};

void usage() {
    std::cout
        << "rigprobe --dna <path> [--header] [--names] [--sweep] [--set name=value ...] [--setfile file] "
           "[--out csv] [--lod N] [--bench N]\n";
}

bool parseInt(const char* s, int& out) {
    char* end = nullptr;
    long v = std::strtol(s, &end, 10);
    if (end == s || *end != '\0') return false;
    out = static_cast<int>(v);
    return true;
}

// 名字 → 索引。GUI 与 raw 允许重名（UE 侧就有），所以支持显式前缀；不带前缀时先 GUI 后 raw。
struct NameIndex {
    std::map<std::string, std::uint16_t> gui;
    std::map<std::string, std::uint16_t> raw;

    void build(const dna::Reader* reader) {
        for (std::uint16_t i = 0; i < reader->getGUIControlCount(); ++i) {
            gui.emplace(std::string(reader->getGUIControlName(i)), i);
        }
        for (std::uint16_t i = 0; i < reader->getRawControlCount(); ++i) {
            raw.emplace(std::string(reader->getRawControlName(i)), i);
        }
    }

    // 0=未找到 1=gui 2=raw
    int resolve(const std::string& spec, std::uint16_t& index) const {
        std::string name = spec;
        if (name.rfind("gui:", 0) == 0) {
            auto it = gui.find(name.substr(4));
            if (it == gui.end()) return 0;
            index = it->second;
            return 1;
        }
        if (name.rfind("raw:", 0) == 0) {
            auto it = raw.find(name.substr(4));
            if (it == raw.end()) return 0;
            index = it->second;
            return 2;
        }
        auto g = gui.find(name);
        if (g != gui.end()) {
            index = g->second;
            return 1;
        }
        auto r = raw.find(name);
        if (r != raw.end()) {
            index = r->second;
            return 2;
        }
        return 0;
    }
};

bool readSetFile(const std::string& path, std::vector<std::string>& into) {
    std::ifstream in(path);
    if (!in) {
        std::cerr << "[FAIL] 读不到 setfile: " << path << "\n";
        return false;
    }
    std::string line;
    while (std::getline(in, line)) {
        if (line.empty() || line[0] == '#') continue;
        into.push_back(line);
    }
    return true;
}

void dumpJointCsv(const char* path, const std::vector<std::string>& jointNames,
                  const rl4::ConstArrayView<float> values, std::size_t stride) {
    std::ofstream out(path);
    out << "joint";
    // 列名按实测语义给（不是猜）：9 = 平移 3 + 旋转 3（欧拉，度）+ 缩放增量 3；
    // 10 = 四元数版（中间 4 个是 qx,qy,qz,qw）。都不是就退化 v<i>，别硬套。
    if (stride == 9) {
        out << ",tx,ty,tz,rx,ry,rz,sx,sy,sz";
    } else if (stride == 10) {
        out << ",tx,ty,tz,qx,qy,qz,qw,sx,sy,sz";
    } else {
        for (std::size_t i = 0; i < stride; ++i) out << ",v" << i;
    }
    out << "\n";
    for (std::size_t j = 0; j < jointNames.size(); ++j) {
        out << jointNames[j];
        for (std::size_t k = 0; k < stride; ++k) {
            const std::size_t at = j * stride + k;
            out << "," << (at < values.size() ? values[at] : 0.0f);
        }
        out << "\n";
    }
}

}  // namespace

int main(int argc, char** argv) {
    Args args;
    for (int i = 1; i < argc; ++i) {
        const std::string a = argv[i];
        auto needValue = [&](const char* what) -> const char* {
            if (i + 1 >= argc) {
                std::cerr << "[FAIL] " << what << " 需要参数\n";
                std::exit(2);
            }
            return argv[++i];
        };
        if (a == "--dna") args.dna = needValue("--dna");
        else if (a == "--out") args.out = needValue("--out");
        else if (a == "--setfile") args.setfile = needValue("--setfile");
        else if (a == "--set") args.sets.emplace_back(needValue("--set"));
        else if (a == "--lod") {
            if (!parseInt(needValue("--lod"), args.lod)) {
                std::cerr << "[FAIL] --lod 必须是整数\n";
                return 2;
            }
        } else if (a == "--bench") {
            if (!parseInt(needValue("--bench"), args.bench) || args.bench < 1) {
                std::cerr << "[FAIL] --bench 必须是正整数\n";
                return 2;
            }
        } else if (a == "--header") args.header = true;
        else if (a == "--names") args.names = true;
        else if (a == "--sweep") args.sweep = true;
        else if (a == "--help" || a == "-h") {
            usage();
            return 0;
        } else {
            std::cerr << "[FAIL] 未知参数: " << a << "\n";
            usage();
            return 2;
        }
    }
    if (args.dna.empty()) {
        usage();
        return 2;
    }

    auto stream = rl4::makeScoped<rl4::FileStream>(
        args.dna.c_str(), rl4::FileStream::AccessMode::Read, rl4::FileStream::OpenMode::Binary);
    if (!stream) {
        std::cerr << "[FAIL] 打不开 DNA: " << args.dna << "\n";
        return 2;
    }
    auto reader = rl4::makeScoped<rl4::BinaryStreamReader>(stream.get());
    reader->read();
    if (!rl4::Status::isOk()) {
        std::cerr << "[FAIL] DNA 解析失败: " << rl4::Status::get().message << "\n";
        return 2;
    }

    const auto guiCount = reader->getGUIControlCount();
    const auto rawCount = reader->getRawControlCount();
    const auto jointCount = reader->getJointCount();
    const auto blendCount = reader->getBlendShapeChannelCount();
    const auto animMapCount = reader->getAnimatedMapCount();
    const auto lodCount = reader->getLODCount();

    std::cout << "dna=" << args.dna << "\n";
    std::cout << "dna_name=" << std::string(reader->getName()) << "\n";
    std::cout << "gui_controls=" << guiCount << "\n";
    std::cout << "raw_controls=" << rawCount << "\n";
    std::cout << "joints=" << jointCount << "\n";
    std::cout << "blend_shapes=" << blendCount << "\n";
    std::cout << "animated_maps=" << animMapCount << "\n";
    std::cout << "lods=" << lodCount << "\n";

    NameIndex index;
    index.build(reader.get());

    if (args.names) {
        for (std::uint16_t i = 0; i < guiCount; ++i) {
            std::cout << "gui\t" << i << "\t" << std::string(reader->getGUIControlName(i)) << "\n";
        }
        for (std::uint16_t i = 0; i < rawCount; ++i) {
            std::cout << "raw\t" << i << "\t" << std::string(reader->getRawControlName(i)) << "\n";
        }
        // 关节名单独打印：模板里的 FACIAL_* 引用要拿它做覆盖率对照，缺哪个骨必须点名。
        for (std::uint16_t i = 0; i < jointCount; ++i) {
            std::cout << "joint\t" << i << "\t" << std::string(reader->getJointName(i)) << "\n";
        }
    }

    auto rigLogic = rl4::makeScoped<rl4::RigLogic>(reader.get());
    if (!rigLogic) {
        std::cerr << "[FAIL] RigLogic 构造失败（DNA 里没有可用的 rig 数据？）\n";
        return 3;
    }
    auto instance = rl4::makeScoped<rl4::RigInstance>(rigLogic.get());
    if (!instance) {
        std::cerr << "[FAIL] RigInstance 构造失败\n";
        return 3;
    }
    instance->setLOD(static_cast<std::uint16_t>(std::max(0, std::min(args.lod, static_cast<int>(lodCount) - 1))));

    // --sweep：一次加载 DNA，逐条控制单独取 +1 求值，输出它实际驱动的关节。
    // 用途：A 侧 84 条表情控制没有骨映射，用 RigLogic 的求值结果当 ground truth 反推。
    // 口径：先全量归零 → 单条置 +1 → calculate → 只报超出阈值的骨（相对静止位的增量）。
    // 输出 TSV：kind \t control \t joint \t tx ty tz rx ry rz sx sy sz
    // 每条控制还会输出一行 control_summary（关节数 + 最大分量），方便没动的控制也被看见。
    if (args.sweep) {
        const float EPS = 1e-4f;
        auto sweepOne = [&](const char* kind, const std::string& name,
                            int setAs, std::uint16_t at) {
            // 归零：GUI 与 raw 都清，避免上一条残留。
            for (std::uint16_t i = 0; i < guiCount; ++i) instance->setGUIControl(i, 0.0f);
            for (std::uint16_t i = 0; i < rawCount; ++i) instance->setRawControl(i, 0.0f);
            if (setAs == 1) instance->setGUIControl(at, 1.0f);
            else if (setAs == 2) instance->setRawControl(at, 1.0f);
            rigLogic->calculate(instance.get());
            const auto outs = instance->getJointOutputs();
            const std::size_t st = jointCount == 0 ? 0 : outs.size() / jointCount;
            int moved = 0;
            float peak = 0.0f;
            for (std::uint16_t j = 0; j < jointCount; ++j) {
                // joint-major：第 j 根骨的 9 个分量在 [j*st, j*st+st)，与 dumpJointCsv 一致。
                const std::size_t base = j * st;
                if (base >= outs.size()) continue;
                const std::size_t avail = std::min(st, outs.size() - base);
                float mx = 0.0f;
                for (std::size_t k = 0; k < avail; ++k) {
                    mx = std::max(mx, std::abs(outs[base + k]));
                }
                if (mx <= EPS) continue;
                ++moved;
                peak = std::max(peak, mx);
                std::cout << kind << "\t" << name << "\t" << reader->getJointName(j);
                for (std::size_t k = 0; k < avail; ++k) std::cout << "\t" << outs[base + k];
                std::cout << "\n";
            }
            std::cout << "summary\t" << kind << "\t" << name << "\t" << moved
                      << "\t" << peak << "\n";
        };
        for (std::uint16_t i = 0; i < guiCount; ++i) {
            sweepOne("gui", std::string(reader->getGUIControlName(i)), 1, i);
        }
        for (std::uint16_t i = 0; i < rawCount; ++i) {
            sweepOne("raw", std::string(reader->getRawControlName(i)), 2, i);
        }
        return 0;
    }

    std::vector<std::string> requested = args.sets;
    if (!args.setfile.empty() && !readSetFile(args.setfile, requested)) return 2;

    int unknown = 0;
    for (const std::string& item : requested) {
        const auto eq = item.find('=');
        if (eq == std::string::npos) {
            std::cerr << "[FAIL] 缺少等号: " << item << "\n";
            ++unknown;
            continue;
        }
        const std::string name = item.substr(0, eq);
        const float value = std::strtof(item.c_str() + eq + 1, nullptr);
        std::uint16_t at = 0;
        const int kind = index.resolve(name, at);
        if (kind == 1) instance->setGUIControl(at, value);
        else if (kind == 2) instance->setRawControl(at, value);
        else {
            std::cerr << "[FAIL] 未知控制名: " << name << "\n";
            ++unknown;
        }
    }
    if (unknown > 0) return 4;

    rigLogic->calculate(instance.get());

    const auto jointOutputs = instance->getJointOutputs();
    const auto blendOutputs = instance->getBlendShapeOutputs();
    const auto animOutputs = instance->getAnimatedMapOutputs();
    const std::size_t stride = jointCount == 0 ? 0 : jointOutputs.size() / jointCount;

    std::cout << "joint_output_stride=" << stride << "\n";
    std::cout << "joint_output_values=" << jointOutputs.size() << "\n";
    std::cout << "blend_output_values=" << blendOutputs.size() << "\n";
    std::cout << "animated_map_values=" << animOutputs.size() << "\n";

    if (args.header) {
        std::cout << "neutral_joint_values=" << rigLogic->getNeutralJointValues().size() << "\n";
    }

    // 预算判据要的是"单次求值"，不是"进程总耗时"（后者含 74MB DNA 加载，会把人骗过去）。
    if (args.bench > 0) {
        const auto t0 = std::chrono::steady_clock::now();
        for (int i = 0; i < args.bench; ++i) {
            rigLogic->calculate(instance.get());
        }
        const auto t1 = std::chrono::steady_clock::now();
        const double us = std::chrono::duration<double, std::micro>(t1 - t0).count() / args.bench;
        std::cout << "eval_us=" << us << "\n";
        std::cout << "bench_iters=" << args.bench << "\n";
    }

    if (!args.out.empty()) {
        std::vector<std::string> jointNames;
        jointNames.reserve(jointCount);
        for (std::uint16_t i = 0; i < jointCount; ++i) {
            jointNames.emplace_back(reader->getJointName(i));
        }
        dumpJointCsv(args.out.c_str(), jointNames, jointOutputs, stride);
        std::cout << "csv=" << args.out << "\n";
    }

    return 0;
}
