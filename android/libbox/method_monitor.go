package libbox

// Method has exactly one TUN. Adapt the v1.13.13 Android monitor to sing-tun's list API.
func (m *platformDefaultInterfaceMonitor) MyInterfaces() []string {
	if name := m.MyInterface(); name != "" {
		return []string{name}
	}
	return nil
}

func (s *interfaceMonitorStub) MyInterfaces() []string { return nil }
