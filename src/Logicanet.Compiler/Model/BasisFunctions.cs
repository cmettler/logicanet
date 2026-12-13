// Copyright 2020 Google LLC
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// Generated for Logicanet from the reference's compiler/expr_translate.py (QL.BasisFunctions(): built-in functions,
// infix operators, analytic functions, and the functions of compiler/processed_functions.csv); changed from the
// original. Regenerate from artifacts/reference/model/functions.json (tools/reference/dump_model.py); the test
// BasisFunctionsAreTheReferences checks that it is current.

using System.Collections.Frozen;

namespace Logicanet.Compiler.Model;

/// <summary>
/// The names the reference compiler treats as functions when it decides whether a call is a function or the value
/// of a predicate (<c>NamesAllocator.FunctionExists</c>). The set does not depend on the engine.
/// </summary>
internal static class BasisFunctions
{
    public static FrozenSet<string> Names { get; } = new[]
    {
        "!", "!=", "%", "&&", "*", "+", "++", "-", "/", "1", "<", "<=", "==", ">", ">=", "Abs", "Acos", "Acosh",
        "AeadDecryptBytes", "AeadDecryptString", "AeadEncrypt", "Agg+", "Agg++", "Aggr", "AnyValue",
        "ApproxCountDistinct", "ApproxQuantiles", "ApproxTopCount", "ApproxTopSum", "ArrayAgg", "ArrayConcat",
        "ArrayConcatAgg", "ArrayLength", "ArrayReverse", "ArrayToString", "Asin", "Asinh", "Atan", "Atan2", "Atanh",
        "Avg", "BitAnd", "BitCastToInt32", "BitCastToInt64", "BitCastToUint32", "BitCastToUint64", "BitCount",
        "BitOr", "BitXor", "ByteLength", "Cast", "Ceil", "CharLength", "Coalesce", "CodePointsToBytes",
        "CodePointsToString", "Concat", "Constraint", "Container", "Corr", "Cos", "Cosh", "Count", "Countif",
        "CovarPop", "CovarSamp", "CumeDist", "CumulativeMax", "CumulativeMin", "CumulativeSum", "CurrentDate",
        "CurrentDatetime", "CurrentTime", "CurrentTimestamp", "Date", "DateAdd", "DateAddDay", "DateDiff",
        "DateDiffDay", "DateFromUnixDate", "DateSub", "DateTrunc", "Datetime", "DatetimeAdd", "DatetimeDiff",
        "DatetimeSub", "DatetimeTrunc", "DenseRank", "Div", "Element", "EndsWith", "Error", "ExactCount", "Exp",
        "FarmFingerprint", "FirstValue", "FlagValue", "Floor", "Format", "FormatDate", "FormatDatetime",
        "FormatTime", "FormatTimestamp", "FromBase32", "FromBase64", "FromHex", "FromProto", "GenerateArray",
        "GenerateDateArray", "GenerateTimestampArray", "GenerateUuid", "Greatest", "HllCountExtract",
        "HllCountInit", "HllCountMerge", "HllCountMergePartial", "IeeeDivide", "If", "Ifnull", "IsInf", "IsNan",
        "IsNull", "Join", "JsonExtract", "JsonExtractScalar", "JsonQuery", "JsonValue", "KeysAddKeyFromRawBytes",
        "KeysKeysetFromJson", "KeysKeysetLength", "KeysKeysetToJson", "KeysNewKeyset", "KeysRotateKeyset", "Lag",
        "LastValue", "Lead", "Least", "Length", "Like", "List", "Ln", "Log", "Log10", "LogicalAnd", "LogicalOr",
        "Lower", "Lpad", "Ltrim", "MagicalEntangle", "Max", "Md5", "Median", "Min", "Mod", "NetFormatIp",
        "NetFormatPackedIp", "NetHost", "NetIpFromString", "NetIpInNet", "NetIpNetMask", "NetIpToString",
        "NetIpTrunc", "NetIpv4FromInt64", "NetIpv4ToInt64", "NetMakeNet", "NetParseIp", "NetParsePackedIp",
        "NetPublicSuffix", "NetRegDomain", "NetSafeIpFromString", "Normalize", "NormalizeAndCasefold", "NthValue",
        "Ntile", "Nullif", "ParseDate", "ParseDatetime", "ParseTime", "ParseTimestamp", "PercentRank",
        "PercentileCont", "PercentileDisc", "Pow", "ProtoDefaultIfNull", "Rand", "Range", "RangeBucket", "RangeOf",
        "Rank", "RegexpContains", "RegexpExtract", "RegexpExtractAll", "RegexpMatch", "RegexpReplace", "Repeat",
        "Replace", "Reverse", "Round", "RowNumber", "Rpad", "Rtrim", "SafeAdd", "SafeConvertBytesToString",
        "SafeDivide", "SafeMultiply", "SafeNegate", "SafeSubtract", "SessionUser", "Set", "Sha1", "Sha256",
        "Sha512", "Sign", "Sin", "Sinh", "Size", "SomeValue", "Sort", "Split", "SqlExpr", "Sqrt", "StAccum",
        "StArea", "StAsbinary", "StAsgeojson", "StAskml", "StAstext", "StBoundary", "StBuffer",
        "StBufferwithtolerance", "StCentroid", "StCentroidAgg", "StClosestpoint", "StContains", "StCoveredby",
        "StCovers", "StDifference", "StDimension", "StDisjoint", "StDistance", "StDwithin", "StEquals",
        "StGeogfromgeojson", "StGeogfromkml", "StGeogfromtext", "StGeogfromwkb", "StGeogpoint",
        "StGeogpointfromgeohash", "StGeohash", "StIntersection", "StIntersects", "StIntersectsbox",
        "StIscollection", "StIsempty", "StLength", "StMakeline", "StMakepolygon", "StMakepolygonoriented",
        "StMaxdistance", "StNumpoints", "StPerimeter", "StSimplify", "StSnaptogrid", "StTouches", "StUnaryunion",
        "StUnion", "StUnionAgg", "StWithin", "StX", "StY", "StartsWith", "StddevPop", "StddevSamp", "String",
        "StringAgg", "Strpos", "Substr", "Sum", "Tan", "Tanh", "Time", "TimeAdd", "TimeDiff", "TimeSub",
        "TimeTrunc", "Timestamp", "TimestampAdd", "TimestampAddDays", "TimestampDiff", "TimestampFromUnixMicros",
        "TimestampFromUnixMillis", "TimestampFromUnixSeconds", "TimestampMicros", "TimestampMillis",
        "TimestampSeconds", "TimestampSub", "TimestampTrunc", "ToBase32", "ToBase64", "ToCodePoints", "ToFloat64",
        "ToHex", "ToInt64", "ToJsonString", "ToProto", "ToString", "ToUInt64", "Trim", "Trunc", "TryCast",
        "TypeRepr", "Unique", "UnixDate", "UnixMicros", "UnixMillis", "UnixSeconds", "Upper", "ValueOfUnnested",
        "VarPop", "VarSamp", "WindowMax", "WindowMin", "WindowSum", "^", "in", "is", "is not", "||",
    }.ToFrozenSet(StringComparer.Ordinal);
}
