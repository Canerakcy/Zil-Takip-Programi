package com.ceselsan.zil_takip_android

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.audiofx.AutomaticGainControl
import android.media.audiofx.NoiseSuppressor
import java.io.BufferedReader
import java.io.IOException
import java.io.InputStreamReader
import java.net.InetSocketAddress
import java.net.Socket
import kotlin.concurrent.thread
import org.json.JSONObject

/**
 * Mikrofonu eşleşmiş bilgisayarın hoparlörüne canlı aktarır.
 *
 * Diğer uzaktan komutlarla aynı TCP kapısını ve kimlik doğrulamayı kullanır:
 * auth -> {"cmd":"talk"} -> {"ok":true} -> ham PCM (16 kHz, 16 bit, tek kanal).
 * Ses Dart'a hiç uğramaz; kayıt ve gönderme bu iş parçacığında yapılır.
 */
class TalkSession(
    private val ip: String,
    private val port: Int,
    private val token: String,
    private val onStarted: () -> Unit,
    private val onEnded: (String?) -> Unit,
) {
    private class TalkException(message: String) : Exception(message)

    @Volatile private var stopped = false
    @Volatile private var socket: Socket? = null

    fun start() {
        thread(name = "Canli konusma") {
            var error: String? = null
            try {
                talk()
            } catch (e: TalkException) {
                error = e.message
            } catch (e: Exception) {
                error = "Bağlantı kesildi."
            }
            onEnded(if (stopped) null else error)
        }
    }

    /** Döngü o anki parçayı gönderip kendisi kapanır; ağ takılıysa 1 sn sonra bağlantı zorla kapatılır. */
    fun stop() {
        if (stopped) return
        stopped = true
        thread {
            Thread.sleep(1000)
            try {
                socket?.close()
            } catch (_: IOException) {
            }
        }
    }

    @SuppressLint("MissingPermission") // İzin, başlatmadan önce Dart tarafında alınır.
    private fun talk() {
        val channel = AudioFormat.CHANNEL_IN_MONO
        val encoding = AudioFormat.ENCODING_PCM_16BIT
        val minSize = AudioRecord.getMinBufferSize(RATE, channel, encoding)
        if (minSize <= 0) throw TalkException("Bu telefonun mikrofonu desteklenmiyor.")
        val mic = AudioRecord(MediaRecorder.AudioSource.MIC, RATE, channel, encoding, maxOf(minSize, RATE))
        try {
            if (mic.state != AudioRecord.STATE_INITIALIZED) {
                throw TalkException("Mikrofon açılamadı. Başka bir uygulama kullanıyor olabilir.")
            }
            if (NoiseSuppressor.isAvailable()) NoiseSuppressor.create(mic.audioSessionId)?.setEnabled(true)
            if (AutomaticGainControl.isAvailable()) AutomaticGainControl.create(mic.audioSessionId)?.setEnabled(true)

            Socket().use { s ->
                socket = s
                s.tcpNoDelay = true
                s.soTimeout = 8000
                s.connect(InetSocketAddress(ip, port), 4000)
                val input = BufferedReader(InputStreamReader(s.getInputStream(), Charsets.UTF_8))
                val output = s.getOutputStream()

                fun ask(message: JSONObject): JSONObject {
                    output.write((message.toString() + "\n").toByteArray(Charsets.UTF_8))
                    output.flush()
                    return JSONObject(input.readLine() ?: throw IOException("kapandı"))
                }

                val auth = ask(JSONObject().put("type", "auth").put("token", token))
                if (!auth.optBoolean("ok")) throw TalkException("Bilgisayar bu telefonu tanımıyor. Yeniden eşleştirin.")
                val reply = ask(JSONObject().put("type", "cmd").put("cmd", "talk"))
                if (!reply.optBoolean("ok")) {
                    val reason = reply.optString("error")
                    throw TalkException(
                        if (reason.startsWith("Bilinmeyen komut")) {
                            "Karşı cihazdaki program canlı konuşmayı desteklemiyor. Bilgisayara yeni sürümü kurun."
                        } else {
                            reason
                        },
                    )
                }

                mic.startRecording()
                if (mic.recordingState != AudioRecord.RECORDSTATE_RECORDING) {
                    throw TalkException("Mikrofon açılamadı. Başka bir uygulama kullanıyor olabilir.")
                }
                onStarted()
                val frame = ByteArray(FRAME_BYTES)
                while (!stopped) {
                    val n = mic.read(frame, 0, frame.size)
                    if (n < 0) throw TalkException("Mikrofon kesildi.")
                    output.write(frame, 0, n)
                }
            }
        } finally {
            mic.release()
        }
    }

    private companion object {
        const val RATE = 16000
        const val FRAME_BYTES = 640 // 20 ms
    }
}
