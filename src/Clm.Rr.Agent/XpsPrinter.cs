using System.Runtime.InteropServices;

namespace Clm.Rr.Agent;

internal static class XpsPrinter
{
    public static async Task SubmitAsync(string printer, string path, string duplex, CancellationToken token)
    {
        IXpsPrintJob? job = null;
        IXpsPrintJobStream? document = null;
        IXpsPrintJobStream? ticket = null;
        try
        {
            Marshal.ThrowExceptionForHR(StartXpsPrintJob(printer, "Library print", null,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out job, out document, out ticket));
            var settings = System.Text.Encoding.UTF8.GetBytes($"""
                <?xml version="1.0" encoding="utf-8"?>
                <psf:PrintTicket version="1" xmlns:psf="http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework"
                    xmlns:psk="http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords"
                    xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
                    <psf:ParameterInit name="psk:JobCopiesAllDocuments"><psf:Value xsi:type="xsd:integer">1</psf:Value></psf:ParameterInit>
                    <psf:Feature name="psk:JobDuplexAllDocumentsContiguously"><psf:Option name="psk:{duplex}" /></psf:Feature>
                    <psf:Feature name="psk:JobNUpAllDocumentsContiguously"><psf:Option name="psk:NUp">
                        <psf:ScoredProperty name="psk:PagesPerSheet"><psf:Value xsi:type="xsd:integer">1</psf:Value></psf:ScoredProperty>
                    </psf:Option></psf:Feature>
                </psf:PrintTicket>
                """);
            Marshal.ThrowExceptionForHR(ticket.Write(settings, checked((uint)settings.Length), out var ticketWritten));
            if (ticketWritten != settings.Length)
                throw new IOException("Windows did not accept the entire print ticket.");
            Marshal.ThrowExceptionForHR(ticket.Close());
            using var input = File.OpenRead(path);
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                Marshal.ThrowExceptionForHR(document.Write(buffer, checked((uint)count), out var written));
                if (written != count)
                {
                    throw new IOException("Windows did not accept the entire print document.");
                }
            }

            Marshal.ThrowExceptionForHR(document.Close());
            var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
            while (true)
            {
                Marshal.ThrowExceptionForHR(job.GetJobStatus(out var status));
                if (status.Completion == 1)
                {
                    return;
                }

                if (status.Completion is 2 or 3)
                {
                    throw new IOException($"Windows could not complete the print submission (0x{status.Error:X8}).");
                }

                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new IOException("Print submission is still unconfirmed. Ask staff to check the printer before retrying.");
                }

                await Task.Delay(250, token);
            }
        }
        catch (Exception ex) when (ex is IOException or COMException or OperationCanceledException)
        {
            if (job is not null)
            {
                var result = job.Cancel();
                if (result < 0)
                {
                    AgentWorker.Log($"Could not cancel an unconfirmed print submission: 0x{result:X8}.");
                }
            }
            throw;
        }
        finally
        {
            if (ticket is not null) Marshal.ReleaseComObject(ticket);
            if (document is not null) Marshal.ReleaseComObject(document);
            if (job is not null) Marshal.ReleaseComObject(job);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobStatus
    {
        public uint JobId;
        public uint Document;
        public uint Page;
        public uint PageTotal;
        public int Completion;
        public int Error;
    }

    [ComImport, Guid("5ab89b06-8194-425f-ab3b-d7a96e350161"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IXpsPrintJob
    {
        [PreserveSig] int Cancel();
        [PreserveSig] int GetJobStatus(out JobStatus status);
    }

    [ComImport, Guid("7a77dc5f-45d6-4dff-9307-d8cb846347ca"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IXpsPrintJobStream
    {
        [PreserveSig] int Read([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] buffer,
            uint count, out uint read);
        [PreserveSig] int Write([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] buffer,
            uint count, out uint written);
        [PreserveSig] int Close();
    }

    [DllImport("XpsPrint.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int StartXpsPrintJob(string printerName, string jobName, string? outputFile,
        IntPtr progressEvent, IntPtr completionEvent, IntPtr printablePages, uint printablePagesCount,
        out IXpsPrintJob job, out IXpsPrintJobStream document, out IXpsPrintJobStream ticket);
}
