package com.ceselsan.zil_takip_android

import android.view.WindowManager
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel

class MainActivity : FlutterActivity() {
    private var talk: TalkSession? = null

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        val channel = MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "zil_takip/talk")
        channel.setMethodCallHandler { call, result ->
            when (call.method) {
                "start" -> {
                    talk?.stop()
                    // Eski oturumun geç gelen bildirimi yenisini etkilemesin diye kimlik geri gönderilir.
                    val id = call.argument<Int>("id")
                    var session: TalkSession? = null
                    session = TalkSession(
                        ip = call.argument<String>("ip")!!,
                        port = call.argument<Int>("port")!!,
                        token = call.argument<String>("token")!!,
                        onStarted = { runOnUiThread { channel.invokeMethod("started", mapOf("id" to id)) } },
                        onEnded = { error ->
                            runOnUiThread {
                                if (talk === session) {
                                    talk = null
                                    window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                                }
                                channel.invokeMethod("ended", mapOf("id" to id, "error" to error))
                            }
                        },
                    )
                    talk = session
                    window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    session.start()
                    result.success(null)
                }
                "stop" -> {
                    talk?.stop()
                    result.success(null)
                }
                else -> result.notImplemented()
            }
        }
    }

    // Uygulamadan çıkılınca mikrofon açık kalmasın.
    override fun onStop() {
        talk?.stop()
        super.onStop()
    }
}
