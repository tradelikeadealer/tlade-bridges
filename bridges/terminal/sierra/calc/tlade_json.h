// TLADe — C++ copy of MiniJson (tools/indicatorV3/calc/TLADeLevels.cs), the small JSON reader the C# calc uses: objects,
// arrays, numbers, strings, true/false/null, and nothing else to link. Same grammar, same quirks (the ':' after a key is
// skipped, not checked), so the C++ reads every payload and golden file exactly as the C# does.
// Objects keep their insertion order (as the C# Dictionary enumerates); a repeated key keeps its first slot and takes the
// last value. Strings are UTF-8 (a \uXXXX escape is encoded to UTF-8, a surrogate pair joined).
// A value is 16 bytes (a tag and a union): the golden files hold tens of millions of numbers.
#pragma once

#include <cstdint>
#include <optional>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace tlade {

struct JVal;
using JArr = std::vector<JVal>;
using JObj = std::vector<std::pair<std::string, JVal>>;

struct JVal
{
    enum Type : uint8_t { Null, Bool, Num, Str, Arr, Obj };
    Type t = Null;
    union { double n; bool b; std::string* s; JArr* a; JObj* o; };

    JVal() : n(0) { }
    explicit JVal(double v) : t(Num), n(v) { }
    static JVal boolean(bool v) { JVal j; j.t = Bool; j.b = v; return j; }
    static JVal str(std::string v) { JVal j; j.t = Str; j.s = new std::string(std::move(v)); return j; }
    static JVal arr() { JVal j; j.t = Arr; j.a = new JArr(); return j; }
    static JVal obj() { JVal j; j.t = Obj; j.o = new JObj(); return j; }
    JVal(const JVal&) = delete;
    JVal& operator=(const JVal&) = delete;
    JVal(JVal&& x) noexcept : t(x.t), n(x.n) { x.t = Null; x.n = 0; }
    JVal& operator=(JVal&& x) noexcept { if (this != &x) { free(); t = x.t; n = x.n; x.t = Null; x.n = 0; } return *this; }
    ~JVal() { free(); }
    void free();

    bool isNull() const { return t == Null; }
    bool isNum() const { return t == Num; }
    bool isStr() const { return t == Str; }
    bool isBool() const { return t == Bool; }
    bool isArr() const { return t == Arr; }
    bool isObj() const { return t == Obj; }

    /// dictionary.TryGetValue: the value at a key, nullptr when the key is absent (or this is not an object).
    const JVal* get(const std::string& k) const;
    /// dictionary[key]: throws when absent (KeyNotFoundException).
    const JVal& at(const std::string& k) const;
    bool has(const std::string& k) const { return get(k) != nullptr; }
    /// (List<object>)x: throws when not an array.
    const JArr& list() const { if (t != Arr) throw std::runtime_error("Unable to cast to List<object>"); return *a; }
    const JObj& dict() const { if (t != Obj) throw std::runtime_error("Unable to cast to Dictionary<string, object>"); return *o; }
    /// (double)x: throws when not a number.
    double num() const { if (t != Num) throw std::runtime_error("Unable to cast to double"); return n; }
    const std::string& string() const { if (t != Str) throw std::runtime_error("Unable to cast to string"); return *s; }
    bool boolean() const { if (t != Bool) throw std::runtime_error("Unable to cast to bool"); return b; }
};

namespace MiniJson {
    /// MiniJson.Parse: throws (std::exception) where the C# throws.
    JVal parse(const std::string& s);
    /// MiniJson.Num: the number at a key, or none (absent key, null, another type, o not an object or null).
    std::optional<double> num(const JVal* o, const std::string& k);
}

} // namespace tlade
