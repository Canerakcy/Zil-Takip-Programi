// Canlı konuşma: mikrofonu eşleşmiş bilgisayarın hoparlörüne aktarır. Kayıt
// ve ağ işi yerel tarafta (TalkSession.kt) yapılır; burada yalnızca izin,
// bilgisayarın güncel adresini bulma ve düğmenin durumu yönetilir.
import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:permission_handler/permission_handler.dart';

import 'remote_control.dart';

enum TalkState { idle, connecting, live }

class TalkController extends ChangeNotifier {
  static const _channel = MethodChannel('zil_takip/talk');

  /// Mikrofonun açık unutulmasına karşı üst sınır.
  static const maxDuration = Duration(minutes: 5);

  final void Function(String message) onError;

  TalkState state = TalkState.idle;
  String? peerId;
  Duration elapsed = Duration.zero;
  Timer? _timer;
  int _id = 0;
  bool _disposed = false;

  TalkController({required this.onError}) {
    _channel.setMethodCallHandler(_onNative);
  }

  /// [locate], bilgisayara ulaşıp güncel adresini ('peer_ip', 'peer_port') döndürür.
  Future<void> start(
      PairedDevice peer, Future<Map<String, dynamic>> Function() locate) async {
    if (state != TalkState.idle) return;
    final id = ++_id;
    peerId = peer.peerId;
    _set(TalkState.connecting);
    try {
      final permission = await Permission.microphone.request();
      if (id != _id) return;
      if (!permission.isGranted) {
        _fail('Konuşmak için mikrofon izni gerekiyor. Telefonun uygulama ayarlarından izin verin.');
        return;
      }
      final address = await locate();
      if (id != _id) return;
      final ip = address['peer_ip'] as String?;
      if (ip == null) throw Exception('adres yok');
      await _channel.invokeMethod<void>('start', {
        'id': id,
        'ip': ip,
        'port': (address['peer_port'] as num?)?.toInt() ?? peer.controlPort,
        'token': peer.token,
      });
    } catch (_) {
      if (id == _id) _fail("'${peer.name}' cihazına ulaşılamadı. Aynı Wi-Fi ağında mı?");
    }
  }

  void stop() {
    if (state == TalkState.idle) return;
    _id++; // bu oturumdan sonradan gelecek bildirimleri yok say
    unawaited(_channel.invokeMethod<void>('stop').catchError((_) {}));
    _set(TalkState.idle);
  }

  Future<void> _onNative(MethodCall call) async {
    final args = Map<String, dynamic>.from(call.arguments as Map);
    if (args['id'] != _id) return;
    if (call.method == 'started') {
      elapsed = Duration.zero;
      _set(TalkState.live);
      _timer = Timer.periodic(const Duration(seconds: 1), (_) {
        elapsed += const Duration(seconds: 1);
        if (elapsed >= maxDuration) {
          stop();
        } else {
          notifyListeners();
        }
      });
      unawaited(HapticFeedback.mediumImpact()); // "konuşabilirsiniz"
    } else if (call.method == 'ended') {
      final error = args['error'] as String?;
      if (error == null) {
        _set(TalkState.idle);
      } else {
        _fail(error);
      }
    }
  }

  void _fail(String message) {
    _set(TalkState.idle);
    if (!_disposed) onError(message);
  }

  void _set(TalkState next) {
    _timer?.cancel();
    _timer = null;
    state = next;
    if (next == TalkState.idle) peerId = null;
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    stop();
    _channel.setMethodCallHandler(null);
    super.dispose();
  }
}
