package com.dotnative.plugins

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.provider.OpenableColumns
import java.io.InputStream
import java.util.concurrent.Executors

/**
 * Implements the generated [FilePickerApi] (DotNative.FilePicker.Contracts.g.kt, generated from FilePickerContract.cs).
 * Requests arrive on the main looper; file I/O runs on a single worker thread and completes the
 * [NativeResult] from there (the SDK marshals the reply back to the main looper).
 */
class FilePickerPlugin(private val activity: Activity) : FilePickerApi {
    private val io = Executors.newSingleThreadExecutor()
    private val files = mutableMapOf<Long, Uri>()
    private val streams = mutableMapOf<Long, InputStream>()
    private var next = 0L
    private var picking = false
    private var operation: Long? = null
    private var pending: (() -> Unit)? = null
    private var pickerCode: Int? = null

    init {
        FilePickerApiChannel.register(this)
        val contract = FilePickerApiChannel.contract
        val channel = NativeChannels.channel(contract.name, contract.version)
        channel.onDetach = { io.shutdown() }
        channel.onReset = {
            io.execute {
                streams.values.forEach { runCatching { it.close() } }
                streams.clear()
                files.clear()
            }
        }
    }

    override fun pick(operation: Long, result: NativeResult<FilePickerSelection?>) =
        choose(operation, result, false) { it.firstOrNull() }

    override fun pickMany(operation: Long, result: NativeResult<List<FilePickerSelection>>) =
        choose(operation, result, true) { it }

    private fun <T> choose(
        operation: Long,
        result: NativeResult<T>,
        many: Boolean,
        convert: (List<FilePickerSelection>) -> T,
    ) {
        if (picking) {
            result.failure(NativeChannelException("busy", "A picker is already open"))
            return
        }
        if (activity.isFinishing || activity.isDestroyed) {
            result.failure(NativeChannelException("unavailable", "Activity is not available"))
            return
        }
        picking = true
        this.operation = operation
        pending = { result.success(convert(emptyList())) }
        try {
            val intent =
                Intent(Intent.ACTION_OPEN_DOCUMENT)
                    .addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*")
                    .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, many)
            val code =
                NativeChannels.launch(activity, intent) { status, data ->
                    picking = false
                    pending = null
                    pickerCode = null
                    val clip = data?.clipData
                    val uris =
                        if (many && clip != null) {
                            (0 until clip.itemCount).mapNotNull { clip.getItemAt(it).uri }.distinct()
                        } else {
                            listOfNotNull(data?.data)
                        }
                    if (status != Activity.RESULT_OK || uris.isEmpty()) {
                        result.success(convert(emptyList()))
                        return@launch
                    }
                    io.execute {
                        val selected = mutableListOf<FilePickerSelection>()
                        try {
                            for (uri in uris) {
                                var name = "Selected file"
                                var size: Long? = null
                                activity.contentResolver
                                    .query(
                                        uri,
                                        arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE),
                                        null,
                                        null,
                                        null,
                                    )
                                    ?.use { cursor ->
                                        if (cursor.moveToFirst()) {
                                            if (!cursor.isNull(0)) name = cursor.getString(0)
                                            if (!cursor.isNull(1)) size = cursor.getLong(1)
                                        }
                                    }
                                val handle = id()
                                files[handle] = uri
                                selected.add(FilePickerSelection(handle, name, size))
                            }
                            NativeChannels.main.post {
                                result.success(convert(selected))
                                if (result.isCancelled && !io.isShutdown)
                                    io.execute { selected.forEach { files.remove(it.handle) } }
                            }
                        } catch (error: Exception) {
                            selected.forEach { files.remove(it.handle) }
                            result.failure(accessFailed(error))
                        }
                    }
                }
            pickerCode = code
            result.onCancel {
                picking = false
                NativeChannels.cancelResult(code)
                runCatching { activity.finishActivity(code) }
            }
        } catch (error: Exception) {
            picking = false
            result.failure(
                NativeChannelException("unavailable", error.message ?: "No document picker available")
            )
        }
    }

    override fun cancelPick(operation: Long, result: NativeResult<Unit>) {
        if (operation == this.operation) {
            pending?.invoke()
            pending = null
            this.operation = null
            picking = false
            pickerCode?.let {
                NativeChannels.cancelResult(it)
                activity.finishActivity(it)
            }
            pickerCode = null
        }
        result.success(Unit)
    }

    override fun openRead(handle: Long, result: NativeResult<Long>) {
        work(result, discard = { streams.remove(it)?.close() }) {
            val uri = files[handle] ?: error("File handle closed")
            val id = id()
            streams[id] = activity.contentResolver.openInputStream(uri) ?: error("Cannot open file")
            id
        }
    }

    override fun read(handle: Long, count: Int, result: NativeResult<ByteArray>) {
        work(result) {
            val stream = streams[handle] ?: error("Stream closed")
            require(count in 1..65536)
            val bytes = ByteArray(count)
            val n = stream.read(bytes)
            bytes.copyOf(if (n < 0) 0 else n)
        }
    }

    override fun closeStream(handle: Long, result: NativeResult<Unit>) {
        work(result) { streams.remove(handle)?.close() ?: Unit }
    }

    override fun releaseFile(handle: Long, result: NativeResult<Unit>) {
        work(result) {
            files.remove(handle)
            Unit
        }
    }

    /**
     * Runs [body] on the I/O thread and completes [result] on the main looper. When the caller is
     * gone by then (session reset), [discard] gives back what [body] created.
     */
    private fun <T> work(result: NativeResult<T>, discard: (T) -> Unit = {}, body: () -> T) {
        io.execute {
            try {
                val value = body()
                NativeChannels.main.post {
                    result.success(value)
                    if (result.isCancelled && !io.isShutdown)
                        io.execute { runCatching { discard(value) } }
                }
            } catch (error: Exception) {
                result.failure(accessFailed(error))
            }
        }
    }

    private fun accessFailed(error: Exception) =
        NativeChannelException("file_access_failed", error.message ?: "Cannot access file")

    private fun id(): Long {
        check(next < Long.MAX_VALUE && files.size + streams.size < 256)
        return ++next
    }
}
