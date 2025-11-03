using BillTracker.Models;
using Microsoft.Playwright;
using System;
using System.Collections.Generic;
using System.Text;

namespace BillScraper.Interfaces;

public interface IBillScraper
{
    Task LoginAsync(IPage page);

    Task<BillRecord> FetchBillDataAsync(IPage page);
}