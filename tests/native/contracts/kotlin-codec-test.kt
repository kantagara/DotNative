package com.dotnative.contractsample

import com.dotnative.plugins.*
import java.math.BigDecimal
import java.net.URI
import java.time.Duration
import java.time.Instant
import java.util.UUID
import kotlin.system.exitProcess

// Plain-JVM unit tests of the Kotlin typed values (ChannelValues.kt) and the golden DTO codecs.
// Nothing here touches android.*: the SDK's Android-dependent classes are only compiled, not run.

var checks = 0
val failures = mutableListOf<String>()

fun check(condition: Boolean, name: String) {
    checks++
    if (!condition) {
        failures.add(name)
        println("FAIL $name")
    }
}

/** Goes through the real wire codec so integer/double tags are what a C# peer would see. */
fun <T> roundTrip(codec: ChannelCodec<T>, value: T, path: String = "value"): Any? {
    val wire = PluginCodec.decode(PluginCodec.encode(codec.encode(value)))
    codec.decode(ChannelReader(wire, path))
    return wire
}

fun decodeError(codec: ChannelCodec<*>, wire: Any?, path: String = "echoScalars.value"): String? =
    try {
        codec.decode(ChannelReader(wire, path))
        null
    } catch (error: ChannelDecodeException) {
        check(error.code == "invalid_argument", "decode errors carry invalid_argument")
        error.message
    }

fun sameWire(a: Any?, b: Any?): Boolean =
    when {
        a is ByteArray && b is ByteArray -> a.contentEquals(b)
        a is Double && b is Double -> (a.isNaN() && b.isNaN()) || a.toRawBits() == b.toRawBits()
        a is Map<*, *> && b is Map<*, *> -> a.size == b.size && a.all { (k, v) -> b.containsKey(k) && sameWire(v, b[k]) }
        a is List<*> && b is List<*> -> a.size == b.size && a.indices.all { sameWire(a[it], b[it]) }
        else -> a == b
    }

fun scalars(low: Boolean) =
    Scalars(
        flag = !low,
        i8 = if (low) Byte.MIN_VALUE else Byte.MAX_VALUE,
        i16 = if (low) Short.MIN_VALUE else Short.MAX_VALUE,
        i32 = if (low) Int.MIN_VALUE else Int.MAX_VALUE,
        i64 = if (low) Long.MIN_VALUE else Long.MAX_VALUE,
        u8 = if (low) UByte.MIN_VALUE else UByte.MAX_VALUE,
        u16 = if (low) UShort.MIN_VALUE else UShort.MAX_VALUE,
        u32 = if (low) UInt.MIN_VALUE else UInt.MAX_VALUE,
        u64 = if (low) ULong.MIN_VALUE else ULong.MAX_VALUE,
        f32 = if (low) Float.NEGATIVE_INFINITY else Float.MAX_VALUE,
        f64 = if (low) Double.NaN else Double.MAX_VALUE,
        money = BigDecimal(if (low) "-79228162514264337593543950335" else "0.0000000000000000000000000001"),
        text = if (low) "" else "čćž 😄 \u0000end",
        blob = if (low) ByteArray(0) else byteArrayOf(0, -1, 1),
        memory = if (low) ByteArray(0) else byteArrayOf(9, 8, 7),
        `when` = ChannelDateTime(if (low) Long.MIN_VALUE else Long.MAX_VALUE, if (low) -840 else 840),
        elapsed = ChannelDuration(if (low) Long.MIN_VALUE else Long.MAX_VALUE),
        id = UUID.fromString(if (low) "00000000-0000-0000-0000-000000000000" else "123e4567-e89b-12d3-a456-426614174000"),
        link = URI(if (low) "relative/path?x=1" else "https://example.com/a?b=1#c"),
        shade = if (low) Shade.Light else Shade.Unknown(77),
        priority = if (low) Priority.Low else Priority.Unknown(5),
    )

fun tree(depth: Int): Tree =
    Tree("n$depth", if (depth == 0) emptyList() else listOf(tree(depth - 1), Tree("leaf", emptyList())))

fun main() {
    // Integer boundaries and the exact range messages.
    check(ChannelCodecs.i8.decode(ChannelReader(-128L)) == Byte.MIN_VALUE, "i8 min")
    check(ChannelCodecs.u8.decode(ChannelReader(255L)) == UByte.MAX_VALUE, "u8 max")
    check(ChannelCodecs.u16.decode(ChannelReader(65535L)) == UShort.MAX_VALUE, "u16 max")
    check(ChannelCodecs.u32.decode(ChannelReader(4294967295L)) == UInt.MAX_VALUE, "u32 max")
    check(ChannelCodecs.i64.decode(ChannelReader(Long.MIN_VALUE)) == Long.MIN_VALUE, "i64 min")
    check(ChannelCodecs.u64.decode(ChannelReader(-1L)) == ULong.MAX_VALUE, "u64 bit pattern -1 is max")
    check(ChannelCodecs.u64.encode(ULong.MAX_VALUE) == -1L, "u64 max encodes as -1")
    check(decodeError(ChannelCodecs.u8, 300L, "echoScalars.value.u8") == "echoScalars.value.u8: 300 is out of range for UInt8", "u8 range message")
    check(decodeError(ChannelCodecs.u8, -1L) == "echoScalars.value: -1 is out of range for UInt8", "u8 negative")
    check(decodeError(ChannelCodecs.i8, 128L)?.endsWith("128 is out of range for Int8") == true, "i8 range")
    check(decodeError(ChannelCodecs.i32, 2147483648L)?.endsWith("is out of range for Int32") == true, "i32 range")
    check(decodeError(ChannelCodecs.u32, 4294967296L)?.endsWith("is out of range for UInt32") == true, "u32 range")
    check(decodeError(ChannelCodecs.i32, "x") == "echoScalars.value: expected integer, got string", "type mismatch")
    check(decodeError(ChannelCodecs.string, 1L) == "echoScalars.value: expected string, got integer", "string mismatch")
    check(decodeError(ChannelCodecs.bool, null) == "echoScalars.value: expected bool, got null", "bool mismatch")

    // Floats: tag 8; float narrows, double accepts integers, NaN and infinities survive.
    check(ChannelCodecs.f32.decode(ChannelReader(0.1)) == 0.1f, "f32 narrows")
    check(ChannelCodecs.f64.decode(ChannelReader(3L)) == 3.0, "f64 accepts tag 3")
    check(ChannelCodecs.f64.decode(ChannelReader(Double.NaN)).isNaN(), "NaN")
    check(ChannelCodecs.f32.decode(ChannelReader(Double.POSITIVE_INFINITY)) == Float.POSITIVE_INFINITY, "infinity")
    check(ChannelCodecs.f32.encode(0.5f) == 0.5, "f32 widens")

    // Decimal, UUID, URI, date/time.
    check(ChannelCodecs.decimal.decode(ChannelReader("12.50")) == BigDecimal("12.50"), "decimal keeps scale")
    check(ChannelCodecs.decimal.encode(BigDecimal("12.50")) == "12.50", "decimal text")
    check(decodeError(ChannelCodecs.decimal, "1e5") == "echoScalars.value: '1e5' is not a valid decimal", "decimal rejects exponent")
    check(decodeError(ChannelCodecs.uuid, "nope") == "echoScalars.value: 'nope' is not a valid UUID", "uuid invalid")
    check(ChannelCodecs.uuid.encode(UUID.fromString("123E4567-E89B-12D3-A456-426614174000")) == "123e4567-e89b-12d3-a456-426614174000", "uuid lowercase D format")
    check(decodeError(ChannelCodecs.uri, "http://exa mple")?.contains("is not a valid URI") == true, "uri invalid")
    val instant = Instant.parse("2024-02-29T12:34:56.789012300Z")
    val dateTime = ChannelDateTime.of(instant, 60)
    check(dateTime.toInstant() == instant && dateTime.offsetMinutes == 60, "instant conversion")
    check(ChannelDateTime.of(Instant.EPOCH.minusNanos(100)).ticks == -1L && ChannelDateTime(-1).toInstant() == Instant.EPOCH.minusNanos(100), "negative ticks")
    check(ChannelDuration.of(Duration.ofMillis(1500)).ticks == 15_000_000L && ChannelDuration(15_000_000L).toDuration() == Duration.ofMillis(1500), "duration conversion")
    check(decodeError(ChannelCodecs.dateTime, listOf(1L)) == "echoScalars.value: expected [ticks, offsetMinutes]", "datetime shape")
    check(decodeError(ChannelCodecs.dateTime, listOf(1L, 841L))?.contains("[1]: 841 is out of range for an offset") == true, "datetime offset range")

    // Collections and keys.
    val ints = ChannelCodecs.map(ChannelKeys.i32, ChannelCodecs.string)
    check(ints.decode(ChannelReader(mapOf("-5" to "a", "7" to "b"))) == mapOf(-5 to "a", 7 to "b"), "int keys decode")
    check(ints.encode(mapOf(Int.MIN_VALUE to "x")) == mapOf("-2147483648" to "x"), "int keys encode as decimal strings")
    check(decodeError(ints, mapOf("x" to "a"), "m") == "m[x]: 'x' is not a valid Int32 key", "bad key message")
    check(decodeError(ChannelCodecs.map(ChannelKeys.u8, ChannelCodecs.string), mapOf("256" to "a"), "m")?.contains("not a valid UInt8 key") == true, "key range")
    check(ChannelCodecs.map(ChannelKeys.u64, ChannelCodecs.i32).decode(ChannelReader(mapOf("18446744073709551615" to 1L))) == mapOf(ULong.MAX_VALUE to 1), "u64 keys")
    check(decodeError(ChannelCodecs.list(ChannelCodecs.i32), listOf(1L, 1L shl 40), "numbers") == "numbers[1]: 1099511627776 is out of range for Int32", "list index path")
    check(ChannelCodecs.list(ChannelCodecs.nullable(ChannelCodecs.string)).decode(ChannelReader(listOf("a", null))) == listOf("a", null), "nullable elements")

    // Missing members, defaults and unknown keys.
    val args = ChannelReader.arguments(mapOf("point" to mapOf("x" to 1.0, "y" to 2.0)), "describe")
    check(args.read(ShadeCodec, "shade", Shade.Dark) == Shade.Dark, "missing optional argument uses the default")
    check(args.read(ChannelCodecs.nullable(ChannelCodecs.i32), "precision", null) == null, "missing nullable default null")
    check(args.read(ChannelCodecs.nullable(ChannelCodecs.i32), "precision") == null, "missing nullable member is null")
    try {
        args.read(ChannelCodecs.i32, "a")
        check(false, "missing required member")
    } catch (error: ChannelDecodeException) {
        check(error.message == "describe.a: is required", "missing required message: ${error.message}")
    }
    check(ChannelReader.arguments(null, "reset").read(ChannelCodecs.string, "p", "d") == "d", "null arguments mean empty")
    check(PointCodec.decode(ChannelReader(mapOf("x" to 1L, "y" to 2.5, "extra" to "ignored"))) == Point(1.0, 2.5), "unknown record keys are ignored")
    check(ProgressCodec.decode(ChannelReader(mapOf("step" to 1L, "total" to 2L))) == Progress(1, 2, ""), "default record member")
    check(ProgressCodec.encode(Progress(1, 2, "m")) == mapOf("step" to 1L, "total" to 2L, "msg" to "m"), "NativeName member on the wire")

    // Enums keep unknown values.
    check(ShadeCodec.decode(ChannelReader(99L)) == Shade.Unknown(99), "unknown enum preserved")
    check(ShadeCodec.encode(Shade.Unknown(99)) == 99L, "unknown enum echoed")
    check(ShadeCodec.decode(ChannelReader(1L)) === Shade.Dark, "known enum")
    check(PriorityCodec.decode(ChannelReader(200L)) === Priority.High, "byte enum")
    check(decodeError(PriorityCodec, 256L)?.contains("out of range for UInt8") == true, "byte enum range")

    // DTO round trips through the wire codec, including boundaries and nesting.
    for (low in listOf(true, false)) {
        val value = scalars(low)
        val wire = PluginCodec.decode(PluginCodec.encode(ScalarsCodec.encode(value)))
        check(sameWire(wire, ScalarsCodec.encode(ScalarsCodec.decode(ChannelReader(wire, "value")))), "scalars round trip low=$low")
    }
    check(sameWire(roundTrip(ScalarsCodec, scalars(false)), ScalarsCodec.encode(scalars(false))), "scalars wire fidelity")
    val empty = Nullables(null, null, null, null, null, null, null, null, null, null, null, null, null, null)
    check(sameWire(roundTrip(NullablesCodec, empty), NullablesCodec.encode(empty)), "nullables null")
    check(NullablesCodec.decode(ChannelReader(emptyMap<String, Any?>())) == empty, "missing nullable members decode to null")
    val full = Nullables(false, Int.MIN_VALUE, ULong.MAX_VALUE, Double.NEGATIVE_INFINITY, BigDecimal("12.5"), "", ByteArray(0), ChannelDateTime(0), ChannelDuration(-1), UUID.randomUUID(), URI("x:y"), Shade.Dark, Point(-0.0, 1e300), scalars(false))
    check(sameWire(roundTrip(NullablesCodec, full), NullablesCodec.encode(full)), "nullables set")
    val none = Collections(emptyList(), emptyList(), emptyList(), emptyList(), emptyMap(), emptyMap(), emptyMap(), null)
    check(sameWire(roundTrip(CollectionsCodec, none), CollectionsCodec.encode(none)), "empty collections")
    val some =
        Collections(
            listOf(Int.MIN_VALUE, 0, Int.MAX_VALUE), listOf("a", "", "čć"), listOf(Point(1.0, 2.0), Point(Double.POSITIVE_INFINITY, Double.NEGATIVE_INFINITY)),
            listOf("x", null, ""), mapOf("a" to Long.MIN_VALUE, "b" to Long.MAX_VALUE), mapOf(Int.MIN_VALUE to "min", -1 to "neg"),
            mapOf("p" to listOf(Point(0.0, 0.0)), "q" to emptyList()), tree(3),
        )
    check(sameWire(roundTrip(CollectionsCodec, some), CollectionsCodec.encode(some)), "populated collections with nested tree")
    check(CollectionsCodec.decode(ChannelReader(CollectionsCodec.encode(some))).tree == some.tree, "tree decodes structurally")
    val badTree = (CollectionsCodec.encode(some) as Map<*, *>).toMutableMap()
    badTree["tree"] = mapOf("name" to "r", "children" to listOf(mapOf("name" to 1L, "children" to emptyList<Any?>())))
    check(decodeError(CollectionsCodec, badTree, "echoCollections.value") == "echoCollections.value.tree.children[0].name: expected string, got integer", "nested path")

    // Errors.
    val error = SampleNotFoundException("gone", "d")
    check(error.code == "sample.not_found" && error.message == "gone" && error.details == "d", "typed error")
    check(ChannelErrors.describe(error).code == "sample.not_found", "describe typed error")
    check(ChannelErrors.describe(IllegalStateException("boom")).code == "native_error", "other throw is native_error")
    check(ChannelErrors.describe(ChannelDecodeException("p", "r")).let { it.code == "invalid_argument" && it.message == "p: r" }, "decode error is invalid_argument")

    if (failures.isEmpty()) {
        println("PASS Kotlin typed values and golden codecs: $checks checks")
        exitProcess(0)
    }
    println("FAILED ${failures.size} of $checks checks")
    exitProcess(1)
}
