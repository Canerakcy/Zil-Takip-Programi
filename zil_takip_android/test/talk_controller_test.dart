import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:zil_takip_android/remote_control.dart';
import 'package:zil_takip_android/talk_controller.dart';

void main() {
  final messenger = TestWidgetsFlutterBinding.ensureInitialized().defaultBinaryMessenger;
  const talk = MethodChannel('zil_takip/talk');
  const permissions = MethodChannel('flutter.baseflow.com/permissions/methods');
  final peer = PairedDevice(peerId: 'p', name: 'PC', token: 'gizli');

  late List<MethodCall> calls;
  late List<String> errors;
  late int micPermission;
  late TalkController controller;

  Future<void> native(String method, Map<String, dynamic> args) =>
      messenger.handlePlatformMessage(
          talk.name, talk.codec.encodeMethodCall(MethodCall(method, args)), (_) {});

  setUp(() {
    calls = [];
    errors = [];
    micPermission = 1; // verildi
    messenger.setMockMethodCallHandler(talk, (call) async {
      calls.add(call);
      return null;
    });
    messenger.setMockMethodCallHandler(permissions,
        (call) async => {for (final p in call.arguments as List) p as int: micPermission});
    controller = TalkController(onError: errors.add);
  });

  tearDown(() => controller.dispose());

  test('güncel adrese bağlanır, başlar ve durur', () async {
    await controller.start(peer, () async => {'peer_ip': '192.168.1.5', 'peer_port': 47602});
    expect(calls.single.arguments,
        {'id': 1, 'ip': '192.168.1.5', 'port': 47602, 'token': 'gizli'});
    expect(controller.state, TalkState.connecting);
    await native('started', {'id': 1});
    expect(controller.state, TalkState.live);
    controller.stop();
    expect(controller.state, TalkState.idle);
    expect(calls.last.method, 'stop');
  });

  test('bilgisayar keserse nedenini söyler, eski oturumu yok sayar', () async {
    await controller.start(peer, () async => {'peer_ip': '1.2.3.4'});
    await native('ended', {'id': 0, 'error': 'eski'});
    expect(controller.state, TalkState.connecting);
    await native('ended', {'id': 1, 'error': 'Şu anda başka biri konuşuyor.'});
    expect(controller.state, TalkState.idle);
    expect(errors, ['Şu anda başka biri konuşuyor.']);
  });

  test('izin yoksa ya da cihaz bulunamazsa mikrofon açılmaz', () async {
    micPermission = 0;
    await controller.start(peer, () async => {'peer_ip': '1.2.3.4'});
    micPermission = 1;
    await controller.start(peer, () async => throw Exception('yok'));
    expect(calls, isEmpty);
    expect(errors.length, 2);
    expect(controller.state, TalkState.idle);
  });
}
