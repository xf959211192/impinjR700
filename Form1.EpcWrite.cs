using Impinj.OctaneSdk;

namespace ImpinjR700
{
    public partial class Form1
    {
        private readonly SemaphoreSlim _antennaSettingsGate = new(1, 1);
        private volatile bool _epcWriteDialogOpen;

        private async void OpenEpcWriteDialog()
        {
            if (_epcWriteDialogOpen)
            {
                return;
            }
            if (GetActiveReader() is not { } reader)
            {
                MessageBox.Show(this, "请先连接 R700 读写器。", "写入标签 EPC");
                return;
            }
            if (_isReading || _readSessionState.IsPaused || _isSignalTestRunning || _gestureExperimentForm?.HasActiveExperiment == true)
            {
                MessageBox.Show(this, "请先停止盘存、模拟测试或正在运行的手势实验。", "写入标签 EPC");
                return;
            }

            _epcWriteDialogOpen = true;
            StopConnectionMonitor();
            var writer = new EpcWriter(reader);
            var preferredAntenna = checkedListAntennas.CheckedItems.OfType<AntennaListItem>()
                .Select(item => item.Port).FirstOrDefault();

            try
            {
                await _antennaSettingsGate.WaitAsync();
                try
                {
                    if (IsDisposed || !ReferenceEquals(GetActiveReader(), reader))
                    {
                        return;
                    }

                    using var dialog = new EpcWriteDialog(preferredAntenna,
                        port => RunEpcOperationAsync(reader, () => writer.Scan(port)),
                        async (port, target, request) =>
                        {
                            await RunEpcOperationAsync(reader, () =>
                            {
                                writer.WriteAndVerify(port, target, request);
                                return true;
                            });
                            AppendLog($"天线 {port} 写入 EPC 并回读成功：{target.Epc} → {request.Epc}");
                        });
                    dialog.ShowDialog(this);
                }
                finally
                {
                    _antennaSettingsGate.Release();
                }
            }
            finally
            {
                _epcWriteDialogOpen = false;
                if (!IsDisposed && HasActiveReader())
                {
                    StartConnectionMonitor();
                }
                else if (!IsDisposed && checkAutoReconnect.Checked && _readerAddress != null)
                {
                    BeginReconnectLoop();
                }
            }
        }

        private async Task<T> RunEpcOperationAsync<T>(ImpinjReader reader, Func<T> operation)
        {
            if (!ReferenceEquals(GetActiveReader(), reader))
            {
                throw new EpcReaderCleanupException("读写器连接已经变化，请关掉此窗口，重新连接并扫描。");
            }

            try
            {
                return await Task.Run(operation);
            }
            catch (EpcReaderCleanupException)
            {
                if (ReferenceEquals(_reader, reader))
                {
                    Disconnect();
                }
                throw;
            }
        }
    }
}
