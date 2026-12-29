using System;

namespace Probe
{
    /// <summary>
    /// 在同一编译中检查三种文本格式、工作簿及独立生成的源码
    /// </summary>
    public static class ProbeEntry
    {
        #region 生成结果验证
        /// <summary>
        /// 对照固定输入校验实际值，窗口项目同时检查标记编译和加载
        /// </summary>
        /// <returns>全部匹配时返回零</returns>
        [STAThread]
        public static int Main()
        {
            var values = string.Join(
                "/",
                Keys.Start,
                (int)State.Ready,
                Codes.MotorTimeout,
                (int)Mode.Ready,
                Errors.CylinderTimeout,
                Example.Keys.Stop
            );
            Console.WriteLine(values);
#if WINDOW_PROBE
            var window = new ProbeWindow();
            window.InitializeComponent();
            Console.WriteLine(window.Title + "/" + window.Tag);
            if (window.Title != Keys.Start || !object.Equals(window.Tag, Mode.Ready))
                return 2;
#endif
            return values == "start/3/1001/3/1002/stop" ? 0 : 1;
        }
        #endregion
    }
}
