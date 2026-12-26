# FlyPin 贴图置顶实验

仅用于 Linux 原型的 Wayland 会话。运行 FlyPin 不会自动修改桌面设置。下列两个附件由用户按自己的桌面环境任选其一。两个适配器都按窗口标识 `org.flypin.pin` 匹配，其他程序也能声明这个标识。

## GNOME Shell 46

检查压缩包中的 metadata.json 和 extension.js。确认后，在本目录打开终端，用当前桌面用户执行以下命令。

```sh
gnome-extensions install ./pin-above@flypin.zip
```

注销并重新登录，打开“扩展”启用“FlyPin 贴图置顶”。GNOME 扩展在桌面外壳中运行，仅在信任其内容时启用。卸载前先在“扩展”中关闭，再执行 `gnome-extensions uninstall pin-above@flypin`。如果已经装有同名扩展，先核对来源，不要直接覆盖。

## KDE Plasma 5.27

在系统设置的窗口规则中导入 `flypin.kwinrule`，检查匹配项和保持在上方的选项，应用后重新打开贴图。撤销时只删除这条规则，不替换整个规则文件。

## 自测

在一扇普通窗口上方贴一张图片，开启鼠标穿透。点击图片下方的窗口，检查它能响应点击且图片仍可见。回到主窗口选择“找回贴图”，确认可拖动。关闭适配器后，窗口层级由桌面管理器决定。

这些附件不负责剪贴板。GNOME 原型另需 wl-copy。
