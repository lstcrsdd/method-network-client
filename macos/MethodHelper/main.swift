import Foundation

PacketFilterKillSwitch.methodClient.recoverAfterUnexpectedExit()
_ = SingboxRunner.shared // Удалить config.json прежней версии до первого запроса XPC.
let delegate = HelperDelegate()
let listener = NSXPCListener(machServiceName: "network.method.client.helper")
listener.delegate = delegate
listener.resume()

print("Method Helper started and listening on XPC")
RunLoop.main.run()
