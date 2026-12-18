cask "trainer-bridge" do
  version "0.1.0"
  sha256 :no_check # Replace with SHA-256 from TrainerBridge-<version>-macos-universal.sha256 on release

  url "https://github.com/lex019020/trainer-bridge/releases/download/mac-v#{version}/TrainerBridge-#{version}-macos-universal.dmg"
  name "Trainer Bridge"
  desc "Use Zwift Click v2 controllers and virtual shifting with MyWhoosh on macOS"
  homepage "https://github.com/lex019020/trainer-bridge"

  depends_on macos: ">= :ventura"

  app "TrainerBridge.app"

  postflight do
    system_command "/usr/bin/xattr",
                   args: ["-cr", "#{appdir}/TrainerBridge.app"],
                   sudo: false
  end

  zap trash: [
    "~/Library/Application Support/TrainerBridge",
  ]
end
