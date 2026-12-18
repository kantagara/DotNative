package com.dotnative.plugins

import java.math.BigDecimal
import java.net.URI
import java.time.Duration
import java.time.Instant
import java.util.UUID

// Typed contract values (docs/plugin-channels.md). This file does not
// touch android.* so it can be unit tested on a plain JVM.

/** Base class of every error a native implementation reports with a stable code. */
open class NativeChannelException(
    val code: String,
    message: String,
    val details: Any? = null,
) : RuntimeException(message)

/** A request value that does not match its declared type. Replies `invalid_argument`. */
class ChannelDecodeException(val path: String, val reason: String) :
    NativeChannelException("invalid_argument", if (path.isEmpty()) reason else "$path: $reason")

/** `DateTimeOffset`: 100 ns ticks since the Unix epoch (UTC) and the offset in minutes. */
data class ChannelDateTime(val ticks: Long, val offsetMinutes: Int = 0) {
    fun toInstant(): Instant =
        Instant.ofEpochSecond(
            Math.floorDiv(ticks, TICKS_PER_SECOND),
            Math.floorMod(ticks, TICKS_PER_SECOND) * 100,
        )

    companion object {
        const val TICKS_PER_SECOND = 10_000_000L

        fun of(instant: Instant, offsetMinutes: Int = 0): ChannelDateTime =
            ChannelDateTime(instant.epochSecond * TICKS_PER_SECOND + instant.nano / 100, offsetMinutes)
    }
}

/** `TimeSpan`: 100 ns ticks. */
data class ChannelDuration(val ticks: Long) {
    fun toDuration(): Duration =
        Duration.ofSeconds(
            Math.floorDiv(ticks, ChannelDateTime.TICKS_PER_SECOND),
            Math.floorMod(ticks, ChannelDateTime.TICKS_PER_SECOND) * 100,
        )

    companion object {
        fun of(duration: Duration): ChannelDuration =
            ChannelDuration(duration.seconds * ChannelDateTime.TICKS_PER_SECOND + duration.nano / 100)
    }
}

/** Converts between a Kotlin value and the codec tree (`PluginCodec` values). */
interface ChannelCodec<T> {
    fun decode(reader: ChannelReader): T

    fun encode(value: T): Any?
}

/** Parses and formats the decimal string keys of integer-keyed maps. */
interface ChannelKeyCodec<K> {
    val typeName: String

    fun parse(text: String): K?

    fun format(key: K): String
}

class ChannelReader(val value: Any?, val path: String = "") {
    companion object {
        /** Root reader of a call's argument map (`null` means no arguments). */
        fun arguments(value: Any?, method: String): ChannelReader =
            ChannelReader(value ?: emptyMap<String, Any?>(), method)
    }

    val kind: String
        get() =
            when (value) {
                null -> "null"
                is Boolean -> "bool"
                is Long -> "integer"
                is Double -> "double"
                is String -> "string"
                is ByteArray -> "bytes"
                is Map<*, *> -> "map"
                is List<*> -> "list"
                else -> value.javaClass.simpleName
            }

    fun fail(reason: String): ChannelDecodeException = ChannelDecodeException(path, reason)

    fun mismatch(expected: String): ChannelDecodeException = fail("expected $expected, got $kind")

    fun child(name: String): String = if (path.isEmpty()) name else "$path.$name"

    private fun members(): Map<*, *> = value as? Map<*, *> ?: throw mismatch("map")

    /**
     * Decodes member `name` of the map at this reader. A missing member is `null` for
     * nullable codecs and an error otherwise.
     */
    fun <T> read(codec: ChannelCodec<T>, name: String): T {
        val map = members()
        if (!map.containsKey(name)) {
            if (codec is NullableCodec<*>) return codec.decode(ChannelReader(null, child(name)))
            throw ChannelDecodeException(child(name), "is required")
        }
        return codec.decode(ChannelReader(map[name], child(name)))
    }

    /** Like `read`, but a missing member yields `fallback`. */
    fun <T> read(codec: ChannelCodec<T>, name: String, fallback: T): T {
        val map = members()
        if (!map.containsKey(name)) return fallback
        return codec.decode(ChannelReader(map[name], child(name)))
    }

    fun integer(typeName: String, min: Long, max: Long): Long {
        val n = value as? Long ?: throw mismatch("integer")
        if (n < min || n > max) throw fail("$n is out of range for $typeName")
        return n
    }

    fun int64(): Long = value as? Long ?: throw mismatch("integer")

    fun double(): Double =
        when (value) {
            is Double -> value
            is Long -> value.toDouble()
            else -> throw mismatch("number")
        }

    fun string(): String = value as? String ?: throw mismatch("string")

    fun elements(): List<ChannelReader> {
        val list = value as? List<*> ?: throw mismatch("list")
        return list.mapIndexed { index, item -> ChannelReader(item, "$path[$index]") }
    }

    fun entries(): List<Pair<String, ChannelReader>> {
        val map = members()
        return map.entries.map { (key, item) -> (key as String) to ChannelReader(item, "$path[$key]") }
    }
}

private class IntegerCodec<T>(
    private val typeName: String,
    private val min: Long,
    private val max: Long,
    private val make: (Long) -> T,
    private val raw: (T) -> Long,
) : ChannelCodec<T> {
    override fun decode(reader: ChannelReader): T = make(reader.integer(typeName, min, max))

    override fun encode(value: T): Any? = raw(value)
}

private class SimpleKey<K>(
    override val typeName: String,
    private val parser: (String) -> K?,
    private val formatter: (K) -> String,
) : ChannelKeyCodec<K> {
    override fun parse(text: String): K? = parser(text)

    override fun format(key: K): String = formatter(key)
}

/** Marker for codecs that accept `null`; a missing member decodes to `null`. */
class NullableCodec<T>(private val inner: ChannelCodec<T>) : ChannelCodec<T?> {
    override fun decode(reader: ChannelReader): T? = if (reader.value == null) null else inner.decode(reader)

    override fun encode(value: T?): Any? = if (value == null) null else inner.encode(value)
}

private class ListCodec<T>(private val element: ChannelCodec<T>) : ChannelCodec<List<T>> {
    override fun decode(reader: ChannelReader): List<T> = reader.elements().map { element.decode(it) }

    override fun encode(value: List<T>): Any? = value.map { element.encode(it) }
}

private class MapCodec<K, V>(
    private val keys: ChannelKeyCodec<K>,
    private val element: ChannelCodec<V>,
) : ChannelCodec<Map<K, V>> {
    override fun decode(reader: ChannelReader): Map<K, V> {
        val result = LinkedHashMap<K, V>()
        for ((text, entry) in reader.entries()) {
            val key = keys.parse(text) ?: throw entry.fail("'$text' is not a valid ${keys.typeName} key")
            result[key] = element.decode(entry)
        }
        return result
    }

    override fun encode(value: Map<K, V>): Any? {
        val result = LinkedHashMap<String, Any?>()
        for ((key, item) in value) result[keys.format(key)] = element.encode(item)
        return result
    }
}

private val DECIMAL = Regex("-?[0-9]+(\\.[0-9]+)?")
private val UUID_TEXT = Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")

/** Codecs of the contract type table. Generated code composes these with the combinators. */
object ChannelCodecs {
    val bool: ChannelCodec<Boolean> =
        object : ChannelCodec<Boolean> {
            override fun decode(reader: ChannelReader): Boolean = reader.value as? Boolean ?: throw reader.mismatch("bool")

            override fun encode(value: Boolean): Any? = value
        }
    val i8: ChannelCodec<Byte> =
        IntegerCodec("Int8", Byte.MIN_VALUE.toLong(), Byte.MAX_VALUE.toLong(), { it.toByte() }, { it.toLong() })
    val i16: ChannelCodec<Short> =
        IntegerCodec("Int16", Short.MIN_VALUE.toLong(), Short.MAX_VALUE.toLong(), { it.toShort() }, { it.toLong() })
    val i32: ChannelCodec<Int> =
        IntegerCodec("Int32", Int.MIN_VALUE.toLong(), Int.MAX_VALUE.toLong(), { it.toInt() }, { it.toLong() })
    val i64: ChannelCodec<Long> = IntegerCodec("Int64", Long.MIN_VALUE, Long.MAX_VALUE, { it }, { it })
    val u8: ChannelCodec<UByte> = IntegerCodec("UInt8", 0, 255, { it.toUByte() }, { it.toLong() })
    val u16: ChannelCodec<UShort> = IntegerCodec("UInt16", 0, 65535, { it.toUShort() }, { it.toLong() })
    val u32: ChannelCodec<UInt> = IntegerCodec("UInt32", 0, 4294967295L, { it.toUInt() }, { it.toLong() })

    /** `ulong` travels as the two's-complement bit pattern of a signed 64-bit integer. */
    val u64: ChannelCodec<ULong> =
        IntegerCodec("UInt64", Long.MIN_VALUE, Long.MAX_VALUE, { it.toULong() }, { it.toLong() })
    val f32: ChannelCodec<Float> =
        object : ChannelCodec<Float> {
            override fun decode(reader: ChannelReader): Float = reader.double().toFloat()

            override fun encode(value: Float): Any? = value.toDouble()
        }
    val f64: ChannelCodec<Double> =
        object : ChannelCodec<Double> {
            override fun decode(reader: ChannelReader): Double = reader.double()

            override fun encode(value: Double): Any? = value
        }

    /** Invariant `decimal.ToString()` text; the scale is preserved. */
    val decimal: ChannelCodec<BigDecimal> =
        object : ChannelCodec<BigDecimal> {
            override fun decode(reader: ChannelReader): BigDecimal {
                val text = reader.string()
                if (!DECIMAL.matches(text)) throw reader.fail("'$text' is not a valid decimal")
                return BigDecimal(text)
            }

            override fun encode(value: BigDecimal): Any? = value.toPlainString()
        }
    val string: ChannelCodec<String> =
        object : ChannelCodec<String> {
            override fun decode(reader: ChannelReader): String = reader.string()

            override fun encode(value: String): Any? = value
        }
    val bytes: ChannelCodec<ByteArray> =
        object : ChannelCodec<ByteArray> {
            override fun decode(reader: ChannelReader): ByteArray = reader.value as? ByteArray ?: throw reader.mismatch("bytes")

            override fun encode(value: ByteArray): Any? = value
        }
    val dateTime: ChannelCodec<ChannelDateTime> =
        object : ChannelCodec<ChannelDateTime> {
            override fun decode(reader: ChannelReader): ChannelDateTime {
                val items = reader.elements()
                if (items.size != 2) throw reader.fail("expected [ticks, offsetMinutes]")
                val offset = i32.decode(items[1])
                if (offset < -840 || offset > 840) throw items[1].fail("$offset is out of range for an offset in minutes")
                return ChannelDateTime(items[0].int64(), offset)
            }

            override fun encode(value: ChannelDateTime): Any? = listOf(value.ticks, value.offsetMinutes.toLong())
        }
    val duration: ChannelCodec<ChannelDuration> =
        object : ChannelCodec<ChannelDuration> {
            override fun decode(reader: ChannelReader): ChannelDuration = ChannelDuration(reader.int64())

            override fun encode(value: ChannelDuration): Any? = value.ticks
        }
    val uuid: ChannelCodec<UUID> =
        object : ChannelCodec<UUID> {
            override fun decode(reader: ChannelReader): UUID {
                val text = reader.string()
                if (!UUID_TEXT.matches(text)) throw reader.fail("'$text' is not a valid UUID")
                return UUID.fromString(text)
            }

            override fun encode(value: UUID): Any? = value.toString().lowercase()
        }
    val uri: ChannelCodec<URI> =
        object : ChannelCodec<URI> {
            override fun decode(reader: ChannelReader): URI {
                val text = reader.string()
                return try {
                    URI(text)
                } catch (_: java.net.URISyntaxException) {
                    throw reader.fail("'$text' is not a valid URI")
                }
            }

            override fun encode(value: URI): Any? = value.toString()
        }

    /** Result of a `void` host call or method; encodes to `null`. */
    val unit: ChannelCodec<Unit> =
        object : ChannelCodec<Unit> {
            override fun decode(reader: ChannelReader) = Unit

            override fun encode(value: Unit): Any? = null
        }

    fun <T> nullable(codec: ChannelCodec<T>): ChannelCodec<T?> = NullableCodec(codec)

    fun <T> list(codec: ChannelCodec<T>): ChannelCodec<List<T>> = ListCodec(codec)

    fun <K, V> map(keys: ChannelKeyCodec<K>, codec: ChannelCodec<V>): ChannelCodec<Map<K, V>> = MapCodec(keys, codec)
}

/** Key codecs for dictionaries: `string` or an integer type. */
object ChannelKeys {
    val string: ChannelKeyCodec<String> = SimpleKey("String", { it }, { it })
    val i8: ChannelKeyCodec<Byte> = SimpleKey("Int8", { it.toByteOrNull() }, { it.toString() })
    val i16: ChannelKeyCodec<Short> = SimpleKey("Int16", { it.toShortOrNull() }, { it.toString() })
    val i32: ChannelKeyCodec<Int> = SimpleKey("Int32", { it.toIntOrNull() }, { it.toString() })
    val i64: ChannelKeyCodec<Long> = SimpleKey("Int64", { it.toLongOrNull() }, { it.toString() })
    val u8: ChannelKeyCodec<UByte> = SimpleKey("UInt8", { it.toUByteOrNull() }, { it.toString() })
    val u16: ChannelKeyCodec<UShort> = SimpleKey("UInt16", { it.toUShortOrNull() }, { it.toString() })
    val u32: ChannelKeyCodec<UInt> = SimpleKey("UInt32", { it.toUIntOrNull() }, { it.toString() })
    val u64: ChannelKeyCodec<ULong> = SimpleKey("UInt64", { it.toULongOrNull() }, { it.toString() })
}
