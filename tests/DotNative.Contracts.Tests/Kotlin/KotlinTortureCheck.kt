// Runtime checks of the generated torture contract (plain JVM, codecs only). Compiled and run by
// KotlinEmitterTests together with the generated Torture.g.kt.
package com.dotnative.torture.check

import com.dotnative.plugins.*
import com.dotnative.torture.*
import java.math.BigDecimal
import java.net.URI
import java.util.UUID

private var checks = 0
private var failures = 0

private fun check(condition: Boolean, what: String) {
    checks++
    if (!condition) {
        failures++
        println("FAIL $what")
    }
}

private fun reader(value: Any?) = ChannelReader(value, "")

private fun throwsDecode(what: String, block: () -> Unit) {
    checks++
    try {
        block()
        failures++
        println("FAIL $what: no ChannelDecodeException")
    } catch (_: ChannelDecodeException) {
    }
}

private fun defaults() {
    val d = WithDefaultsCodec.decode(reader(emptyMap<String, Any?>()))
    check(d.count == 3, "count")
    check(d.huge == 9000000000L, "huge")
    check(d.u == 4000000000u, "u")
    check(d.uL == ULong.MAX_VALUE, "ul")
    check(d.b == 255.toUByte(), "b")
    check(d.uS == 65535.toUShort(), "us")
    check(d.sB == (-128).toByte(), "sb")
    check(d.s == (-32768).toShort(), "s")
    check(d.min == Int.MIN_VALUE, "min")
    check(d.lMin == Long.MIN_VALUE, "lmin")
    check(d.f == 1.5f, "f")
    check(d.minute == 1e-5f, "minute")
    check(d.d == 0.25, "d")
    check(d.nan.isNaN(), "nan")
    check(d.inf == Double.POSITIVE_INFINITY, "inf")
    check(d.negInf == Float.NEGATIVE_INFINITY, "negInf")
    check(d.m == BigDecimal("12.50") && d.m.scale() == 2, "m keeps its scale")
    check(d.yes, "yes")
    check(d.text == "a\"b\\c\$d\${e}\n\t\u0001\u00e9\u2028", "text escapes")
    check(d.nothing == null, "nothing")
    check(d.mode === Mode.Auto, "mode")
    check(d.pair == Pair(0, 0), "pair")
    check(d.`when` == ChannelDateTime(-621355968000000000L, 0), "when is 0001-01-01")
    check(d.span == ChannelDuration(0L), "span")
    check(d.id == UUID(0L, 0L), "id")
    check(d.blank == "", "blank")
    check(d.blob == null, "blob")
    check(d.maybeInt == 5, "maybeInt")
    check(d.maybeMode === Mode.On, "maybeMode")
    check(d.neg == -2.0, "neg")
    check(d.whole == 3.0f, "whole")
    check(d.plainDefault === Plain.Second, "plainDefault")
    check(d.flagsDefault === Flags.All, "flagsDefault")
    check(d.bigDefault === Big.Max, "bigDefault")
    check(d.wideDefault === Wide.Min, "wideDefault")
    check(d.objectDefault === Mode.`object`, "objectDefault")
    check(d.nullableText == "x", "nullableText")
    check(d.dollar == "$", "dollar")
    val zero = d.zero
    check(!zero.flag && zero.count == 0L && zero.total == 0uL && zero.f == 0.0f && zero.d == 0.0, "zero numbers")
    check(zero.m == BigDecimal.ZERO && zero.text == "" && zero.blob.isEmpty(), "zero text")
    check(zero.mode.raw == 0L && zero.inner == Pair(0, 0), "zero nested")
    check(zero.maybe == null && zero.list.isEmpty() && zero.map.isEmpty(), "zero collections")
    check(zero.id == UUID(0L, 0L) && zero.span == ChannelDuration(0L), "zero ids")

    // An explicit value wins over the default; an explicit null clears a nullable member.
    val explicit = WithDefaultsCodec.decode(reader(mapOf("count" to 9L, "maybeInt" to null, "text" to "t")))
    check(explicit.count == 9 && explicit.maybeInt == null && explicit.text == "t", "explicit values")
    // Encoders write every member.
    val encoded = WithDefaultsCodec.encode(d) as Map<*, *>
    check(encoded.size == 39 && encoded["uL"] == -1L && encoded["huge"] == 9000000000L, "encoded members ${encoded.size}")
}

private fun enums() {
    check(Wide.fromRaw(Long.MIN_VALUE) === Wide.Min && Wide.fromRaw(Long.MAX_VALUE) === Wide.Max, "wide")
    check(Big.fromRaw(-1L) === Big.Max && Big.Max.raw == -1L, "ulong bit pattern")
    check(Mode.fromRaw(7L) === Mode.`object` && Mode.fromRaw(-1L) === Mode.Off, "mode members")
    check(Mode.fromRaw(55L) == Mode.Unknown(55L), "unknown value")
    check(ModeCodec.encode(Mode.Unknown(55L)) == 55L, "unknown encodes back")
    check(ModeCodec.decode(reader(100L)) === Mode.Auto, "mode decode")
    check(Clash.fromRaw(0L) === Clash.Unknown__ && Clash.fromRaw(1L) === Clash.Companion_ && Clash.fromRaw(2L) === Clash.Unknown_, "clashing members renamed")
    check(Clash.fromRaw(9L) == Clash.Unknown(9L) && ClashCodec.encode(Clash.Unknown__) == 0L, "clash fallback keeps Unknown")
    throwsDecode("sbyte range") { ModeCodec.decode(reader(200L)) }
    check(BigCodec.decode(reader(-1L)) === Big.Max, "big decode")
    check(FlagsCodec.decode(reader(4294967295L)) === Flags.All && FlagsCodec.encode(Flags.All) == 4294967295L, "uint enum")
    throwsDecode("uint enum range") { FlagsCodec.decode(reader(4294967296L)) }
    check(NarrowCodec.decode(reader(-32768L)) === Narrow.Down, "short enum")
    check(SmallCodec.decode(reader(65535L)) === Small.B && TinyCodec.decode(reader(0L)) === Tiny.Nothing, "ushort and byte enums")
    check(PlainCodec.decode(reader(9L)) == Plain.Unknown(9L), "plain unknown")
}

private fun roundTrips() {
    val everything =
        Everything(
            flag = true, i8 = -8, i16 = -16, i32 = -32, i64 = -64,
            u8 = 8.toUByte(), u16 = 16.toUShort(), u32 = 32u, u64 = ULong.MAX_VALUE,
            f32 = 1.25f, f64 = -2.5, money = BigDecimal("-79228162514264337593543950335"), text = "h\u00e9llo",
            blob = byteArrayOf(1, 2, 3), memory = byteArrayOf(), `when` = ChannelDateTime(5L, 60),
            elapsed = ChannelDuration(7L), id = UUID(1L, 2L), link = URI("https://example.com/a?b=c"),
            mode = Mode.Auto, big = Big.Max, wide = Wide.Min, small = Small.B, flags = Flags.All,
            tiny = Tiny.Nothing, narrow = Narrow.Up, plain = Plain.Unknown(42L), pair = Pair(1, 2),
        )
    val tree = EverythingCodec.encode(everything) as Map<*, *>
    check(tree["u64"] == -1L && tree["plain"] == 42L && tree["big"] == -1L, "encoded bit patterns")
    val back = EverythingCodec.decode(reader(tree))
    check(back.u64 == ULong.MAX_VALUE && back.big === Big.Max && back.wide === Wide.Min, "unsigned and enums survive")
    check(back.plain == Plain.Unknown(42L) && back.pair == Pair(1, 2), "unknown enum value and struct survive")
    check(back.blob.contentEquals(byteArrayOf(1, 2, 3)) && back.memory.isEmpty(), "bytes survive")
    check(back.`when` == ChannelDateTime(5L, 60) && back.id == UUID(1L, 2L), "when and id survive")
    check(back.money == everything.money && back.link == everything.link, "decimal and uri survive")

    val matrix =
        Matrix(
            rows = listOf(listOf(1.0, 2.0)), byName = mapOf("a" to listOf(Pair(1, 2))),
            byLong = mapOf(-5L to "x"), byBig = mapOf(ULong.MAX_VALUE to Mode.On),
            bySByte = mapOf((-1).toByte() to 1), byShort = mapOf(3.toShort() to 2),
            byUShort = mapOf(65535.toUShort() to 3), byUInt = mapOf(4000000000u to 4),
            byByte = mapOf(255.toUByte() to 5), ids = listOf(UUID(1L, 2L)),
            links = listOf(URI("http://x")), times = listOf(ChannelDateTime(1L, 0), null),
            spans = mapOf("s" to ChannelDuration(5L), "n" to null), chunks = listOf(byteArrayOf(1)),
            maybePairs = listOf(null, Pair(1, 2)),
            deep = mapOf("a" to mapOf(1 to listOf(BigDecimal("1.5"), null))),
            plains = mapOf("p" to Plain.Second), bigs = listOf(null, Big.Max), nested = null,
        )
    val encoded = MatrixCodec.encode(matrix) as Map<*, *>
    check((encoded["byBig"] as Map<*, *>).keys == setOf("18446744073709551615"), "ulong keys are decimal text")
    check((encoded["byLong"] as Map<*, *>).keys == setOf("-5"), "long keys are decimal text")
    check((encoded["byUInt"] as Map<*, *>).keys == setOf("4000000000"), "uint keys")
    val decoded = MatrixCodec.decode(reader(encoded))
    check(decoded.byBig == matrix.byBig && decoded.byLong == matrix.byLong && decoded.bySByte == matrix.bySByte, "int keys survive")
    check(decoded.byUShort == matrix.byUShort && decoded.byUInt == matrix.byUInt && decoded.byByte == matrix.byByte, "unsigned keys survive")
    check(decoded.deep == matrix.deep && decoded.maybePairs == matrix.maybePairs && decoded.bigs == matrix.bigs, "nested nullables survive")
    check(decoded.times == matrix.times && decoded.spans == matrix.spans && decoded.plains == matrix.plains, "nullable elements survive")
    check(decoded.nested == null && decoded.chunks[0].contentEquals(byteArrayOf(1)), "nullable record and byte arrays")
    throwsDecode("bad key") { MatrixCodec.decode(reader(encoded + ("byLong" to mapOf("abc" to "x")))) }

    val keywords = Keywords(`as` = 1, `fun` = "f", `in` = true, `val` = 2L, `when` = "w", `object` = 3, `class` = 4, `typeof` = "t", `is` = "i", odd_name_x = 5, _9lives = 6, _u = 7)
    val wire = KeywordsCodec.encode(keywords) as Map<*, *>
    check(wire.keys == setOf("as", "fun", "in", "val", "when", "object", "class", "typeof", "is", "odd-name.x", "9lives", "_", "null"), "wire names are never escaped: ${wire.keys}")
    check(KeywordsCodec.decode(reader(wire)) == keywords, "keywords survive")

    check(EmptyCodec.encode(Empty()) == emptyMap<String, Any?>() && EmptyCodec.decode(reader(mapOf<String, Any?>())) == Empty(), "empty record")
    check(ZeroesCodec.decode(reader(ZeroesCodec.encode(WithDefaultsCodec.decode(reader(emptyMap<String, Any?>())).zero))).inner == Pair(0, 0), "zeroes round trip")
}

fun main() {
    defaults()
    enums()
    roundTrips()
    println("kotlin torture checks: $checks, failures: $failures")
    if (failures > 0) {
        System.exit(1)
    }
}
