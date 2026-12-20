# 通用绘制

本目录包含像素混合、文字阴影和分组配色计算。[IShapeCanvas](IShapeCanvas.cs) 表达矩形、圆角矩形及圆形。接口只接收几何和样式参数，不持有 HWND、Win2D 或 COM 对象。

App 选择内容并给出坐标，适配器将绘制请求转给 Windows。Core 与 Windows 互不引用。
