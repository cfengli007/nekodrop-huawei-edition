# Code signing policy / 代码签名政策

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

nekodrop 的代码签名由 [SignPath.io](https://about.signpath.io/) 免费提供，证书由 [SignPath Foundation](https://signpath.org/) 签发。

## English

**Current status:** release installers are signed with SignPath's test certificate, which Windows does not trust yet, so SmartScreen may still warn. Releases switch to the SignPath Foundation certificate once it has been issued. Windows will then show **SignPath Foundation** as the publisher.

### What is signed

The installer `nekodrop-<version>-setup.exe` distributed via [GitHub Releases](https://github.com/zheznanohana/nekodrop/releases) and the official website [nekodrop.studiozhe.com](https://nekodrop.studiozhe.com/en/) — the only official download channels. It is built from this repository by [GitHub Actions](../.github/workflows/build.yml), which submits it to SignPath. SignPath holds the private key for the installer's certificate; it is never in the repository or on a maintainer's computer.

During installation, nekodrop also creates a certificate on your own PC for its small register-proxy driver and then deletes the private key. That certificate is separate from this policy; see the [user guide](USAGE.md).

### Team roles

- **Committers:** [@zheznanohana](https://github.com/zheznanohana), [@Futaoj](https://github.com/Futaoj)
- **Reviewer:** [@zheznanohana](https://github.com/zheznanohana). Pull requests from anyone else are reviewed before they are merged.
- **Approver:** [@zheznanohana](https://github.com/zheznanohana). Signing requests for the release certificate are approved by hand, one release at a time.

### Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. Every connection it can make, including the update check that is on by default and can be turned off, is listed in the [privacy policy](PRIVACY.md). Bundled third-party components are listed in the [credits](CREDITS.md).

### Report a problem

If an installer has an invalid signature or seems to have been tampered with, do not run it, and [open an issue](https://github.com/zheznanohana/nekodrop/issues).

## 中文

**目前状态：** 发布版安装包用的是 SignPath 的测试证书，Windows 还不信任它，所以 SmartScreen 仍可能提示。正式证书签发后，发布版会改用 SignPath Foundation 的证书，届时 Windows 显示的发布者是 **SignPath Foundation**。

### 签名的内容

[GitHub Releases](https://github.com/zheznanohana/nekodrop/releases) 与官方主页 [nekodrop.studiozhe.com](https://nekodrop.studiozhe.com/) 提供的安装包 `nekodrop-<版本>-setup.exe`，这两处为仅有的官方下载渠道。安装包由 [GitHub Actions](../.github/workflows/build.yml) 从本仓库构建，再提交给 SignPath 签名。安装包证书的私钥由 SignPath 保管，不在仓库里，也不在维护者的电脑上。

安装时，nekodrop 还会在你自己的电脑上生成一个证书，用来给小小的寄存器代理驱动签名，然后删除私钥。它和本政策里的证书无关，详见[使用指南](USAGE.zh-CN.md)。

### 团队分工

- **提交者：** [@zheznanohana](https://github.com/zheznanohana)、[@Futaoj](https://github.com/Futaoj)
- **审核者：** [@zheznanohana](https://github.com/zheznanohana)。其他人的 Pull Request 都要先审核再合并。
- **签名批准者：** [@zheznanohana](https://github.com/zheznanohana)。使用正式证书的签名请求，每个版本都由人工批准。

### 隐私政策

除非用户（或安装、操作它的人）明确要求，nekodrop 不会把任何信息发送到其他联网系统。它可能建立的所有连接都列在[隐私说明](PRIVACY.md)里，包括默认开启、可以关闭的更新检查。打包的第三方组件见[致谢与代码来源](CREDITS.zh-CN.md)。

### 报告问题

如果安装包的签名无效，或者看起来被改动过，请不要运行，并[提交 issue](https://github.com/zheznanohana/nekodrop/issues)。
